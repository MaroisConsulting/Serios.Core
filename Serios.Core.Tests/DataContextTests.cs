using Xunit;

namespace Serios.Core.Tests
{
    public class DataContextTests
    {
        [Fact]
        public void Find_ReturnsSameInstanceFromIdentityMap()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var a = dc.Find<Customer>(1);
            var b = dc.Find<Customer>(1);

            Assert.NotNull(a);
            Assert.Same(a, b);
            Assert.Equal("Ann", a!.Name);
        }

        [Fact]
        public void Find_MissingRow_ReturnsNull()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            Assert.Null(dc.Find<Customer>(999));
        }

        [Fact]
        public void GetTable_ReusesTrackedInstances()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var first = dc.Find<Customer>(1)!;
            var all = dc.GetTable<Customer>().ToList();

            Assert.Equal(3, all.Count);
            Assert.Contains(all, c => ReferenceEquals(c, first));
        }

        [Fact]
        public void Where_FiltersInDatabase_WithCapturedValues()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var region = "East";

            var rows = dc.Where<Customer>(c => c.Region == region && c.Active);

            Assert.Equal(new[] { "Ann", "Cy" }, rows.Select(r => r.Name).OrderBy(n => n).ToArray());
        }

        [Fact]
        public void Where_NullAndContainsAndIn()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var ids = new[] { 1, 2 };

            Assert.Single(dc.Where<Customer>(c => c.Rank == null));
            Assert.Equal(2, dc.Where<Customer>(c => ids.Contains(c.CustomerId)).Count);
            Assert.Single(dc.Where<Customer>(c => c.Name.StartsWith("An")));
        }

        [Fact]
        public void Where_UnsupportedExpression_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            Assert.Throws<NotSupportedException>(() => dc.Where<Customer>(c => c.Name.GetHashCode() == 1));
        }

        [Fact]
        public void SubmitChanges_Update_OnlyWritesChangedColumns()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var c = dc.Find<Customer>(1)!;
            c.Name = "Annie";
            dc.SubmitChanges();

            Assert.Contains("UPDATE [Customer] SET [Name] = @Name", log.ToString());

            using var dc2 = db.NewContext();
            Assert.Equal("Annie", dc2.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void SubmitChanges_Insert_ReadsBackGeneratedKey()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = new Customer { Name = "Dee", Active = true };
            dc.InsertOnSubmit(c);
            dc.SubmitChanges();

            Assert.True(c.CustomerId > 3);
            Assert.Same(c, dc.Find<Customer>(c.CustomerId));
        }

        [Fact]
        public void SubmitChanges_InsertsParentBeforeChild_AndPropagatesKey()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var customer = new Customer { Name = "Eve", Active = true };
            var order = new OrderHeader { Customer = customer, Total = 5m };
            dc.InsertOnSubmit(order);      // child registered first on purpose
            dc.InsertOnSubmit(customer);
            dc.SubmitChanges();

            Assert.True(customer.CustomerId > 0);
            Assert.Equal(customer.CustomerId, order.CustomerId);
        }

        [Fact]
        public void SubmitChanges_Delete_RemovesRowAndUntracks()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(2)!;
            dc.DeleteOnSubmit(c);
            dc.SubmitChanges();

            Assert.Null(dc.Find<Customer>(2));
        }

        [Fact]
        public void SubmitChanges_Failure_RollsBackAndRestoresState()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ok = new Customer { Name = "Good", Active = true };
            var bad = new Customer { Name = null!, Active = true }; // NOT NULL violation
            dc.InsertOnSubmit(ok);
            dc.InsertOnSubmit(bad);

            Assert.ThrowsAny<Exception>(() => dc.SubmitChanges());
            Assert.Equal(0, ok.CustomerId);   // generated key put back

            using var dc2 = db.NewContext();
            Assert.Equal(3, dc2.GetTable<Customer>().Count());   // nothing persisted
        }

        [Fact]
        public void ConcurrentUpdate_ThrowsChangeConflict()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
            {
                seed.InsertOnSubmit(new Widget { Name = "W", Version = 1 });
                seed.SubmitChanges();
            }

            using var one = db.NewContext();
            using var two = db.NewContext();
            var a = one.GetTable<Widget>().First();
            var b = two.GetTable<Widget>().First();

            a.Name = "A";
            one.SubmitChanges();

            b.Name = "B";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());
        }

        [Fact]
        public void ObjectTrackingDisabled_ReturnsUntrackedCopies()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            dc.ObjectTrackingEnabled = false;

            var a = dc.Find<Customer>(1)!;
            var b = dc.Find<Customer>(1)!;
            Assert.NotSame(a, b);

            a.Name = "Changed";
            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());   // a read-only context cannot save

            using var dc2 = db.NewContext();
            Assert.Equal("Ann", dc2.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void Refresh_ReloadsAndClearsNulls()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var c = dc.Find<Customer>(1)!;
            c.Name = "Local";
            c.Rank = 99;

            dc.Refresh(c);

            Assert.Equal("Ann", c.Name);
            Assert.Equal(1, c.Rank);
        }

        [Fact]
        public void InsertOnSubmit_AlreadyTracked_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var c = dc.Find<Customer>(1)!;
            Assert.Throws<InvalidOperationException>(() => dc.InsertOnSubmit(c));
        }

        [Fact]
        public void SubmitChanges_KeyChanged_Throws_AndWritesNothing()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 2;          // would redirect the UPDATE to another row
            c.Name = "Changed";

            var ex = Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
            Assert.Contains("CustomerId", ex.Message);

            using var dc2 = db.NewContext();
            Assert.Equal("Ann", dc2.Find<Customer>(1)!.Name);
            Assert.Equal("Bob", dc2.Find<Customer>(2)!.Name);
        }

        [Fact]
        public void SubmitChanges_OnlyKeyChanged_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 77;

            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
        }

        [Fact]
        public void SubmitChanges_KeyPutBack_Saves()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 2;
            c.Name = "Annie";
            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());

            c.CustomerId = 1;
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Equal("Annie", dc2.Find<Customer>(1)!.Name);
            Assert.Equal("Bob", dc2.Find<Customer>(2)!.Name);
        }

        [Fact]
        public void Delete_AfterKeyChanged_DeletesTheRowThatWasLoaded()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 2;
            dc.DeleteOnSubmit(c);
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Null(dc2.Find<Customer>(1));
            Assert.NotNull(dc2.Find<Customer>(2));
        }

        [Fact]
        public void Refresh_AfterKeyChanged_ReloadsTheRowThatWasLoaded()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 2;
            c.Name = "Local";

            dc.Refresh(c);

            Assert.Equal(1, c.CustomerId);
            Assert.Equal("Ann", c.Name);
            dc.SubmitChanges();        // clean again, so nothing to report
        }

        [Fact]
        public void Requery_DoesNotPutBackAChangedKey()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 77;

            var all = dc.GetTable<Customer>().ToList();

            Assert.Contains(all, x => ReferenceEquals(x, c));
            Assert.Equal(77, c.CustomerId);
            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
        }

        [Fact]
        public void Detach_AfterKeyChanged_ReleasesTheIdentity()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            c.CustomerId = 77;
            dc.Detach(c);

            var again = dc.Find<Customer>(1)!;

            Assert.NotSame(c, again);
            Assert.Equal(1, again.CustomerId);
        }

        [Fact]
        public void DeleteThenReinsert_UsesTheNewKeyAfterwards()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(2)!;
            dc.DeleteOnSubmit(c);
            dc.SubmitChanges();

            dc.InsertOnSubmit(c);
            dc.SubmitChanges();
            Assert.True(c.CustomerId > 3);

            c.Name = "Bobby";
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Null(dc2.Find<Customer>(2));
            Assert.Equal("Bobby", dc2.Find<Customer>(c.CustomerId)!.Name);
        }

        [Fact]
        public void Insert_NewParentReachableFromRegisteredChild_IsInsertedToo()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = new Team { Name = "Reds" };
            var player = new Player { Name = "Pat", Team = team };

            dc.InsertOnSubmit(player);      // the team is never registered
            dc.SubmitChanges();

            Assert.True(team.TeamId > 1);
            Assert.Equal(team.TeamId, player.TeamId);

            using var dc2 = db.NewContext();
            Assert.Equal("Reds", dc2.Find<Team>(team.TeamId)!.Name);
            Assert.Equal(team.TeamId, dc2.Find<Player>(player.PlayerId)!.TeamId);
        }

        [Fact]
        public void Insert_NewChildReachableFromRegisteredParent_IsInsertedToo()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = new Team { Name = "Reds" };
            var player = new Player { Name = "Pat" };
            team.Players.Add(player);

            dc.InsertOnSubmit(team);        // the player is never registered
            dc.SubmitChanges();

            Assert.True(player.PlayerId > 1);
            Assert.Equal(team.TeamId, player.TeamId);

            using var dc2 = db.NewContext();
            Assert.Equal(team.TeamId, dc2.Find<Player>(player.PlayerId)!.TeamId);
        }

        [Fact]
        public void Insert_NewChildAddedToLoadedParent_NeedsNoInsertOnSubmit()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = dc.Find<Team>(1)!;
            var player = new Player { Name = "New" };
            team.Players.Add(player);

            dc.SubmitChanges();             // nothing was registered at all

            Assert.True(player.PlayerId > 1);

            using var dc2 = db.NewContext();
            Assert.Equal(2, dc2.Where<Player>(p => p.TeamId == 1).Count);
        }

        [Fact]
        public void Update_LoadedChildPointedAtNewParent_GetsTheGeneratedKey()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var player = dc.Find<Player>(1)!;
            var team = new Team { Name = "Greens" };
            player.Team = team;

            dc.SubmitChanges();             // inserts the team, then updates the player

            Assert.True(team.TeamId > 1);
            Assert.Equal(team.TeamId, player.TeamId);

            using var dc2 = db.NewContext();
            Assert.Equal("Greens", dc2.Find<Team>(team.TeamId)!.Name);
            Assert.Equal(team.TeamId, dc2.Find<Player>(1)!.TeamId);
        }

        [Fact]
        public void Insert_AutoPropertyNavigation_TakesKeyFromSavedParent()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = dc.Find<Team>(1)!;
            var note = new Note { Text = "Hello", Team = team };   // TeamId is still 0

            dc.InsertOnSubmit(note);
            dc.SubmitChanges();

            Assert.Equal(1, note.TeamId);

            using var dc2 = db.NewContext();
            Assert.Equal(1, dc2.Find<Note>(note.NoteId)!.TeamId);
        }

        [Fact]
        public void Insert_AutoPropertyNavigation_NewParentIsInsertedToo()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = new Team { Name = "Reds" };
            var note = new Note { Text = "Hello", Team = team };

            dc.InsertOnSubmit(note);
            dc.SubmitChanges();

            Assert.True(team.TeamId > 1);
            Assert.Equal(team.TeamId, note.TeamId);

            using var dc2 = db.NewContext();
            Assert.Equal(team.TeamId, dc2.Find<Note>(note.NoteId)!.TeamId);
        }

        [Fact]
        public void CancelledInsert_IsNotBroughtBackByReachability()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = new Team { Name = "Reds" };
            var player = new Player { Name = "Pat" };
            team.Players.Add(player);

            dc.InsertOnSubmit(team);
            dc.InsertOnSubmit(player);
            dc.DeleteOnSubmit(player);      // cancels the insert; it is still in team.Players
            dc.SubmitChanges();

            Assert.True(team.TeamId > 1);
            Assert.Equal(0, player.PlayerId);

            var teamId = team.TeamId;
            using var dc2 = db.NewContext();
            Assert.Empty(dc2.Where<Player>(p => p.TeamId == teamId));
        }

        [Fact]
        public void DeletedEntity_StillInParentCollection_IsNotReinserted()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = dc.Find<Team>(1)!;
            var old = team.Players.Single();

            dc.DeleteOnSubmit(old);
            dc.SubmitChanges();

            // The deleted player is still in team.Players; a later save must leave it deleted.
            team.Name = "Renamed";
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Equal("Renamed", dc2.Find<Team>(1)!.Name);
            Assert.Empty(dc2.Where<Player>(p => p.TeamId == 1));
        }

        [Fact]
        public void SubmitChanges_DoesNotLoadNavigationsToWalkTheGraph()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = dc.Find<Team>(1)!;
            var player = dc.Find<Player>(1)!;
            team.Name = "Renamed";
            player.Name = "Renamed";

            var log = new StringWriter();
            dc.Log = log;
            dc.SubmitChanges();

            Assert.Contains("UPDATE [Team]", log.ToString());
            Assert.Contains("UPDATE [Player]", log.ToString());
            Assert.DoesNotContain("SELECT", log.ToString());
        }

        [Fact]
        public void SubmitChanges_Failure_PutsBackKeyCopiedIntoTrackedChild()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var player = dc.Find<Player>(1)!;
            var team = new Team { Name = "Greens" };
            player.Team = team;

            dc.InsertOnSubmit(team);
            dc.InsertOnSubmit(new Team { Name = null! });   // NOT NULL violation, after "Greens" went in

            Assert.ThrowsAny<Exception>(() => dc.SubmitChanges());

            Assert.Equal(0, team.TeamId);       // generated key put back
            Assert.Equal(0, player.TeamId);     // and the copy of it in the tracked child

            using var dc2 = db.NewContext();
            Assert.Equal(1, dc2.Find<Player>(1)!.TeamId);   // nothing persisted
        }

        [Fact]
        public void MoveChildren_ThenDeleteOldParent_UpdatesBeforeTheDelete()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ops = dc.Find<Dept>(1)!;
            foreach (var s in dc.Where<Staff>(x => x.DeptId == 1))
                s.DeptId = 2;

            dc.DeleteOnSubmit(ops);
            dc.SubmitChanges();         // the FK constraint rejects DELETE-before-UPDATE

            using var dc2 = db.NewContext();
            Assert.Null(dc2.Find<Dept>(1));
            Assert.Equal(2, dc2.Where<Staff>(x => x.DeptId == 2).Count);
        }

        [Fact]
        public void DeleteParentAndChildren_ParentRegisteredFirst_DeletesChildrenFirst()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ops = dc.Find<Dept>(1)!;
            var staff = dc.Where<Staff>(x => x.DeptId == 1);

            dc.DeleteOnSubmit(ops);     // parent first, on purpose
            foreach (var s in staff)
                dc.DeleteOnSubmit(s);
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Null(dc2.Find<Dept>(1));
            Assert.Empty(dc2.GetTable<Staff>());
        }

        [Fact]
        public void DeleteOrder_FollowsTheForeignKeyTheRowHas_NotOneChangedInMemory()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ops = dc.Find<Dept>(1)!;
            var staff = dc.Where<Staff>(x => x.DeptId == 1);

            dc.DeleteOnSubmit(ops);
            foreach (var s in staff)
            {
                s.DeptId = 2;           // in memory only: the rows still point at Ops
                dc.DeleteOnSubmit(s);
            }
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Null(dc2.Find<Dept>(1));
            Assert.Empty(dc2.GetTable<Staff>());
        }

        [Fact]
        public void InsertUpdateDelete_InOneCall_RunInDependencyOrder()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ops = dc.Find<Dept>(1)!;
            var sam = dc.Find<Staff>(1)!;
            var kim = dc.Find<Staff>(2)!;

            var created = new Dept { Name = "New" };
            sam.Dept = created;         // new parent: Sam needs its generated key
            kim.DeptId = 2;             // existing parent
            dc.DeleteOnSubmit(ops);     // registered before anything was saved

            var log = new StringWriter();
            dc.Log = log;
            dc.SubmitChanges();

            var sql = log.ToString();
            int insert = sql.IndexOf("INSERT INTO [Dept]", StringComparison.Ordinal);
            int firstUpdate = sql.IndexOf("UPDATE [Staff]", StringComparison.Ordinal);
            int lastUpdate = sql.LastIndexOf("UPDATE [Staff]", StringComparison.Ordinal);
            int delete = sql.IndexOf("DELETE FROM [Dept]", StringComparison.Ordinal);

            Assert.True(insert >= 0 && insert < firstUpdate);
            Assert.True(firstUpdate != lastUpdate);
            Assert.True(lastUpdate < delete);

            using var dc2 = db.NewContext();
            Assert.Null(dc2.Find<Dept>(1));
            Assert.Equal(created.DeptId, dc2.Find<Staff>(1)!.DeptId);
            Assert.Equal(2, dc2.Find<Staff>(2)!.DeptId);
        }

        [Fact]
        public void Insert_ChainOfNewEntities_GoesInParentFirst()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var a = new Node { Name = "a" };
            var b = new Node { Name = "b", Parent = a };
            var c = new Node { Name = "c", Parent = b };

            dc.InsertOnSubmit(c);       // the other two are found through Parent
            dc.SubmitChanges();

            Assert.True(a.NodeId > 0 && a.NodeId < b.NodeId && b.NodeId < c.NodeId);
            Assert.Null(a.ParentId);
            Assert.Equal(a.NodeId, b.ParentId);
            Assert.Equal(b.NodeId, c.ParentId);
        }

        [Fact]
        public void Insert_Cycle_Throws_AndWritesNothing()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var a = new Node { Name = "a" };
            var b = new Node { Name = "b", Parent = a };
            a.Parent = b;

            dc.InsertOnSubmit(a);

            var ex = Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
            Assert.Contains("cycle", ex.Message);

            using var dc2 = db.NewContext();
            Assert.Empty(dc2.GetTable<Node>());
        }

        [Fact]
        public void Insert_NewRowReferringToItself_WithGeneratedKey_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var n = new Node { Name = "n" };
            n.Parent = n;

            dc.InsertOnSubmit(n);

            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
        }

        [Fact]
        public void InsertOnSubmit_OnEntityPendingDelete_CancelsTheDelete()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;
            dc.DeleteOnSubmit(c);
            dc.InsertOnSubmit(c);       // changes its mind: keep the row
            c.Name = "Annie";
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            Assert.Equal(3, dc2.GetTable<Customer>().Count());
            Assert.Equal("Annie", dc2.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void Update_ChecksEveryColumnByDefault()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Region = "North";     // a different column - but the row is no longer what was loaded
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            using var check = db.NewContext();
            Assert.Equal("East", check.Find<Customer>(1)!.Region);
        }

        [Fact]
        public void Update_ColumnLoadedAsNull_IsCheckedWithIsNull()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var c = dc.Find<Customer>(2)!;      // Rank is NULL
            c.Name = "Bobby";
            dc.SubmitChanges();

            Assert.Contains("[Rank] IS NULL", log.ToString());

            using var check = db.NewContext();
            Assert.Equal("Bobby", check.Find<Customer>(2)!.Name);
        }

        [Fact]
        public void UpdateCheckNever_LastWriterWins()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<LastWriterCustomer>(1)!;
            var b = two.Find<LastWriterCustomer>(1)!;

            a.Name = "First";
            one.SubmitChanges();

            var log = new StringWriter();
            two.Log = log;
            b.Name = "Second";
            two.SubmitChanges();

            Assert.DoesNotContain("@concurrency_", log.ToString());

            using var check = db.NewContext();
            Assert.Equal("Second", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void UpdateCheckWhenChanged_OnlyChangedColumnsAreChecked()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();
            using var three = db.NewContext();

            var a = one.Find<MergeCustomer>(1)!;
            var b = two.Find<MergeCustomer>(1)!;
            var c = three.Find<MergeCustomer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Region = "North";     // someone else changed Name, not Region: no conflict
            two.SubmitChanges();

            c.Name = "Anna";        // someone else changed Name too: conflict
            Assert.Throws<ChangeConflictException>(() => three.SubmitChanges());

            using var check = db.NewContext();
            var row = check.Find<Customer>(1)!;
            Assert.Equal("Annie", row.Name);
            Assert.Equal("North", row.Region);
        }

        [Fact]
        public void ConcurrencyCheckColumn_IsAnOrdinaryWritableColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = new CheckedCustomer { Name = "Dee", Active = true };
            dc.InsertOnSubmit(c);
            dc.SubmitChanges();         // Name is written by the INSERT...

            c.Name = "Deedee";
            dc.SubmitChanges();         // ...and by the UPDATE

            using var check = db.NewContext();
            Assert.Equal("Deedee", check.Find<Customer>(c.CustomerId)!.Name);
        }

        [Fact]
        public void ConcurrencyCheckColumn_IsCheckedOnUpdate()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<CheckedCustomer>(1)!;
            var b = two.Find<CheckedCustomer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Region = "North";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());
        }

        [Fact]
        public void VersionMember_IsTheOnlyCheck_AndIsReadBackAfterEachSave()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var w = new Widget { Name = "W" };
            dc.InsertOnSubmit(w);
            dc.SubmitChanges();
            Assert.Equal(1, w.Version);         // the column default, read back

            var log = new StringWriter();
            dc.Log = log;

            w.Name = "X";
            dc.SubmitChanges();

            Assert.Contains("[Version] = @concurrency_Version", log.ToString());
            Assert.DoesNotContain("@concurrency_Name", log.ToString());
            Assert.Equal(2, w.Version);         // bumped by the trigger, read back

            w.Name = "Y";
            dc.SubmitChanges();                 // same instance again: no conflict
            Assert.Equal(3, w.Version);
        }

        [Fact]
        public void GeneratedColumn_IsNeverWritten_AndIsReadBack()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var s = new Stamped { Name = "s", Rev = 99 };
            dc.InsertOnSubmit(s);
            dc.SubmitChanges();

            Assert.Contains("INSERT INTO [Stamped] ([Name]) VALUES (@Name)", log.ToString());
            Assert.Equal(7, s.Rev);             // the column default, not the 99 set in code

            s.Name = "t";
            dc.SubmitChanges();
            Assert.Equal(8, s.Rev);             // bumped by the trigger

            s.Name = "u";
            dc.SubmitChanges();                 // checked against Rev = 8: no conflict
            Assert.Equal(9, s.Rev);
        }

        [Fact]
        public void Delete_RowAlreadyDeleted_IsNotAConflict()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(2)!;
            var b = two.Find<Customer>(2)!;

            one.DeleteOnSubmit(a);
            one.SubmitChanges();

            two.DeleteOnSubmit(b);
            two.SubmitChanges();        // the row is already gone: nothing to do, no exception

            Assert.Empty(two.ChangeConflicts);
            Assert.Null(two.Find<Customer>(2));
        }

        [Fact]
        public void Delete_RowChangedByAnother_IsAConflict()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(2)!;
            var b = two.Find<Customer>(2)!;

            a.Name = "Bobby";
            one.SubmitChanges();

            two.DeleteOnSubmit(b);
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            using var check = db.NewContext();
            Assert.NotNull(check.Find<Customer>(2));
        }

        [Fact]
        public void ChangeConflicts_KeepChanges_MergesAndSaves()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Region = "North";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            var conflict = Assert.Single(two.ChangeConflicts);
            Assert.Same(b, conflict.Object);
            Assert.False(conflict.IsDeleted);
            Assert.False(conflict.IsResolved);

            var member = Assert.Single(conflict.MemberConflicts);
            Assert.Equal("Name", member.Member.Name);
            Assert.Equal("Ann", member.OriginalValue);
            Assert.Equal("Ann", member.CurrentValue);
            Assert.Equal("Annie", member.DatabaseValue);
            Assert.False(member.IsModified);

            two.ChangeConflicts.ResolveAll(RefreshMode.KeepChanges);

            Assert.True(conflict.IsResolved);
            Assert.Equal("Annie", b.Name);      // their change, taken
            Assert.Equal("North", b.Region);    // my change, kept

            two.SubmitChanges();

            using var check = db.NewContext();
            var row = check.Find<Customer>(1)!;
            Assert.Equal("Annie", row.Name);
            Assert.Equal("North", row.Region);
        }

        [Fact]
        public void ChangeConflicts_KeepCurrentValues_ThisClientWins()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Name = "Bee";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            var member = Assert.Single(Assert.Single(two.ChangeConflicts).MemberConflicts);
            Assert.True(member.IsModified);

            two.ChangeConflicts.ResolveAll(RefreshMode.KeepCurrentValues);
            Assert.Equal("Bee", b.Name);

            two.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal("Bee", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void ChangeConflicts_OverwriteCurrentValues_DatabaseWins()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Name = "Bee";
            b.Region = "North";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            two.ChangeConflicts.ResolveAll(RefreshMode.OverwriteCurrentValues);

            Assert.Equal("Annie", b.Name);
            Assert.Equal("East", b.Region);

            var log = new StringWriter();
            two.Log = log;
            two.SubmitChanges();                // nothing left to save
            Assert.DoesNotContain("UPDATE", log.ToString());
        }

        [Fact]
        public void ChangeConflicts_MemberResolvedByHand_ResolvesTheConflict()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Name = "Bee";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            var conflict = Assert.Single(two.ChangeConflicts);
            Assert.Single(conflict.MemberConflicts).Resolve("Annie Bee");

            Assert.True(conflict.IsResolved);   // its only member conflict is resolved
            Assert.Equal("Annie Bee", b.Name);

            two.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal("Annie Bee", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void ContinueOnConflict_CollectsEveryConflict_AndSavesNothing()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var b1 = two.Find<Customer>(1)!;
            var b2 = two.Find<Customer>(2)!;
            var b3 = two.Find<Customer>(3)!;

            one.Find<Customer>(1)!.Name = "Annie";
            one.Find<Customer>(3)!.Name = "Cyrus";
            one.SubmitChanges();

            b1.Region = "North";
            b2.Region = "North";
            b3.Region = "North";

            var ex = Assert.Throws<ChangeConflictException>(() => two.SubmitChanges(ConflictMode.ContinueOnConflict));
            Assert.Contains("2 of 3", ex.Message);
            Assert.Equal(2, two.ChangeConflicts.Count);

            using (var check = db.NewContext())
                Assert.Equal("West", check.Find<Customer>(2)!.Region);   // the one that did not conflict was rolled back too

            // The default mode stops at the first conflict.
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());
            Assert.Single(two.ChangeConflicts);
        }

        [Fact]
        public void ChangeConflicts_UpdateOfDeletedRow_IsDeleted_AndResolvesByUntracking()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(2)!;
            var b = two.Find<Customer>(2)!;

            one.DeleteOnSubmit(a);
            one.SubmitChanges();

            b.Name = "Bobby";
            Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            var conflict = Assert.Single(two.ChangeConflicts);
            Assert.True(conflict.IsDeleted);
            Assert.Empty(conflict.MemberConflicts);
            Assert.Throws<InvalidOperationException>(() => conflict.Resolve(RefreshMode.KeepChanges));

            two.ChangeConflicts.ResolveAll(RefreshMode.KeepChanges);
            Assert.True(conflict.IsResolved);

            two.SubmitChanges();        // the entity is no longer tracked: nothing to save
            Assert.Null(two.Find<Customer>(2));
        }

        [Fact]
        public void Refresh_WithMode_ReconcilesWithTheDatabase()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Region = "North";
            two.Refresh(RefreshMode.KeepChanges, b);

            Assert.Equal("Annie", b.Name);
            Assert.Equal("North", b.Region);

            two.SubmitChanges();        // checked against the refreshed row: no conflict

            using var check = db.NewContext();
            Assert.Equal("North", check.Find<Customer>(1)!.Region);
        }

        [Fact]
        public void Refresh_WithMode_RowGone_Throws()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var a = one.Find<Customer>(2)!;
            var b = two.Find<Customer>(2)!;

            one.DeleteOnSubmit(a);
            one.SubmitChanges();

            Assert.Throws<InvalidOperationException>(() => two.Refresh(RefreshMode.OverwriteCurrentValues, b));
        }

        [Fact]
        public void Requery_DoesNotOverwriteATrackedEntity()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var mine = one.Find<Customer>(1)!;

            two.Find<Customer>(1)!.Name = "Annie";
            two.SubmitChanges();

            // Every way of loading the row again returns the same object, unchanged.
            Assert.Same(mine, one.GetTable<Customer>().Single(c => c.CustomerId == 1));
            Assert.Same(mine, one.Where<Customer>(c => c.CustomerId == 1).Single());
            Assert.Same(mine, one.Query<Customer>("SELECT * FROM Customer WHERE CustomerId = @id", new { id = 1 }).Single());
            Assert.Equal("Ann", mine.Name);

            one.Refresh(mine);          // the way to ask for the current values
            Assert.Equal("Annie", mine.Name);
        }

        [Fact]
        public void Requery_DoesNotHideAConflict()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();

            var mine = one.Find<Customer>(1)!;

            two.Find<Customer>(1)!.Name = "Annie";
            two.SubmitChanges();

            // Loading the row again must not quietly bring the check up to date:
            // the save is still judged against what this context first saw.
            one.GetTable<Customer>().ToList();
            mine.Region = "North";

            Assert.Throws<ChangeConflictException>(() => one.SubmitChanges());
        }

        [Fact]
        public void NonColumnProperties_AreNeverWritten()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var c = new RichCustomer
            {
                Name = "Dee",
                Active = true,
                Tags = { "a", "b" },
                Orders = new List<OrderHeader>(),
                Extra = new Dictionary<string, string> { ["k"] = "v" },
                Anything = new object(),
                OrderCount = 5
            };
            dc.InsertOnSubmit(c);
            dc.SubmitChanges();

            Assert.Contains("INSERT INTO [Customer] ([Name], [Region], [Active], [Rank]) VALUES (@Name, @Region, @Active, @Rank)", log.ToString());

            c.Name = "Deedee";
            dc.SubmitChanges();

            Assert.DoesNotContain("Tags", log.ToString());
            Assert.DoesNotContain("Orders", log.ToString());
            Assert.DoesNotContain("Extra", log.ToString());
            Assert.DoesNotContain("Anything", log.ToString());
            Assert.DoesNotContain("OrderCount", log.ToString());

            using var check = db.NewContext();
            Assert.Equal("Deedee", check.Find<Customer>(c.CustomerId)!.Name);
        }

        [Fact]
        public void NonColumnProperties_DoNotMakeAnEntityDirty()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<RichCustomer>(1)!;

            var log = new StringWriter();
            dc.Log = log;

            c.Tags = new List<string> { "x" };
            c.Extra = new Dictionary<string, string>();
            c.Anything = 42;
            c.OrderCount = 9;
            dc.SubmitChanges();

            Assert.Equal("", log.ToString());       // nothing to save, nothing sent
        }

        [Fact]
        public void NotMappedProperty_IsFilledFromAQueryColumn_ButNeverSaved()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Query<RichCustomer>("SELECT *, 42 AS OrderCount FROM Customer WHERE CustomerId = 1").Single();
            Assert.Equal(42, c.OrderCount);

            var log = new StringWriter();
            dc.Log = log;
            c.Name = "Annie";
            dc.SubmitChanges();

            Assert.Contains("UPDATE [Customer] SET [Name] = @Name", log.ToString());
            Assert.DoesNotContain("OrderCount", log.ToString());
        }

        [Fact]
        public void EnumProperty_IsAColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<RichCustomer>(1)!;      // Rank is 1
            Assert.Equal(Tier.Silver, c.Rank);
            Assert.Null(dc.Find<RichCustomer>(2)!.Rank);

            c.Rank = Tier.Gold;
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal(3, check.Find<Customer>(1)!.Rank);
        }

        [Fact]
        public void ColumnAttribute_MakesANonScalarPropertyAColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var loaded = dc.Find<ForcedCustomer>(1)!;
            Assert.Equal("East", loaded.Region);

            var c = new ForcedCustomer { Name = "Dee", Active = true, Region = "South" };
            dc.InsertOnSubmit(c);
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal("South", check.Find<Customer>(c.CustomerId)!.Region);
        }

        [Fact]
        public void ResultColumnNamedLikeANavigation_IsIgnored()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            // "Team" is a navigation property on Player, not a column.
            var p = dc.Query<Player>("SELECT *, 'x' AS Team FROM Player WHERE PlayerId = 1").Single();

            Assert.Equal("Old", p.Name);
            Assert.Equal(1, p.TeamId);
        }

        [Fact]
        public void Connection_IsOpenedOnDemand_AndClosedAfterEachOperation()
        {
            using var db = new Db(shared: true);
            using var conn = db.NewClosedConnection();
            using var dc = new TestContext(conn);

            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);   // constructing a context opens nothing
            Assert.Same(conn, dc.Connection);

            var c = dc.Find<Customer>(1)!;
            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);   // closed again after the query

            c.Name = "Annie";
            dc.SubmitChanges();
            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);   // and after the save

            using var check = db.NewContext();
            Assert.Equal("Annie", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void Connection_SuppliedOpen_IsLeftOpen()
        {
            using var db = new Db();

            using (var dc = db.NewContext())
            {
                dc.Find<Customer>(1);
                Assert.Equal(System.Data.ConnectionState.Open, db.Connection.State);
            }

            Assert.Equal(System.Data.ConnectionState.Open, db.Connection.State);    // not even on Dispose
        }

        [Fact]
        public void BeginTransaction_KeepsTheConnectionOpen_UntilCommit()
        {
            using var db = new Db(shared: true);
            using var conn = db.NewClosedConnection();
            using var dc = new TestContext(conn);

            dc.BeginTransaction();
            Assert.Equal(System.Data.ConnectionState.Open, conn.State);
            Assert.NotNull(dc.Transaction);

            dc.Find<Customer>(1)!.Name = "Annie";
            dc.SubmitChanges();
            Assert.Equal(System.Data.ConnectionState.Open, conn.State);     // the transaction is still open

            dc.Commit();
            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);
            Assert.Null(dc.Transaction);

            using var check = db.NewContext();
            Assert.Equal("Annie", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void BeginTransaction_Rollback_UndoesTheSave_AndClosesTheConnection()
        {
            using var db = new Db(shared: true);
            using var conn = db.NewClosedConnection();
            using var dc = new TestContext(conn);

            dc.BeginTransaction();
            dc.Find<Customer>(1)!.Name = "Annie";
            dc.SubmitChanges();
            dc.Rollback();

            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);

            using var check = db.NewContext();
            Assert.Equal("Ann", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void Transaction_AssignedByTheCaller_IsUsed_AndLeftToTheCaller()
        {
            using var db = new Db(shared: true);
            using var conn = db.NewClosedConnection();
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var dc = new TestContext(conn);

            dc.Transaction = tx;
            dc.Find<Customer>(1)!.Name = "Annie";
            dc.SubmitChanges();         // runs inside tx and does not commit it

            tx.Rollback();              // the caller decides
            dc.Transaction = null;

            Assert.Equal(System.Data.ConnectionState.Open, conn.State);     // the caller opened it, the caller closes it

            using var check = db.NewContext();
            Assert.Equal("Ann", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void Transaction_FromAnotherConnection_IsRejected()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            using var other = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            other.Open();
            using var tx = other.BeginTransaction();

            Assert.Throws<InvalidOperationException>(() => { dc.Transaction = tx; });
        }

        [Fact]
        public void TransactionScope_IsJoined_AndNoLocalTransactionIsStarted()
        {
            using var db = new Db();
            using var conn = new RecordingConnection(db.Connection);
            using var dc = new TestContext(conn);

            using (var scope = new System.Transactions.TransactionScope())
            {
                var ambient = System.Transactions.Transaction.Current;

                dc.Find<Customer>(1)!.Name = "Annie";
                dc.SubmitChanges();

                Assert.Equal(0, conn.BeginTransactionCount);        // the scope is the transaction
                var enlisted = Assert.Single(conn.Enlistments);     // enlisted once, for the query and the save together
                Assert.Equal(ambient, enlisted);

                scope.Complete();
            }

            dc.Find<Customer>(2)!.Name = "Bobby";
            dc.SubmitChanges();

            Assert.Equal(1, conn.BeginTransactionCount);            // outside a scope it manages its own again
            Assert.Single(conn.Enlistments);

            using var check = db.NewContext();
            Assert.Equal("Annie", check.Find<Customer>(1)!.Name);
            Assert.Equal("Bobby", check.Find<Customer>(2)!.Name);
        }

        [Fact]
        public void TransactionScope_ConnectionOpenedInside_StaysOpenForTheScope()
        {
            using var db = new Db(shared: true);
            using var conn = new RecordingConnection(db.NewClosedConnection());
            using var dc = new TestContext(conn);

            using (var scope = new System.Transactions.TransactionScope())
            {
                dc.Find<Customer>(1);
                Assert.Equal(System.Data.ConnectionState.Open, conn.State);     // enlisted, so kept open

                dc.Find<Customer>(2);
                Assert.Equal(1, conn.OpenCount);

                scope.Complete();
            }

            dc.Find<Customer>(3);       // the first operation outside the scope closes it
            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);
            Assert.Equal(1, conn.OpenCount);
        }

        [Fact]
        public void DeleteOnSubmit_UntrackedEntity_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Throws<InvalidOperationException>(() => dc.DeleteOnSubmit(new Customer { CustomerId = 1 }));
        }

        [Fact]
        public void Attach_AlreadyTracked_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<Customer>(1)!;

            Assert.Throws<InvalidOperationException>(() => dc.Attach(c));
        }

        [Fact]
        public void Attach_KeyAlreadyInUse_ThrowsDuplicateKey()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            dc.Find<Customer>(1);
            var other = new Customer { CustomerId = 1, Name = "Ann", Region = "East", Active = true, Rank = 1 };

            var ex = Assert.Throws<DuplicateKeyException>(() => dc.Attach(other));
            Assert.Same(other, ex.Object);
        }

        [Fact]
        public void Attach_EntityFromAnotherContext_SavesChangesMadeAfterwards()
        {
            using var db = new Db();

            Customer detached;
            using (var first = db.NewContext())
                detached = first.Find<Customer>(1)!;

            using var dc = db.NewContext();
            dc.Attach(detached);
            detached.Name = "Annie";
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal("Annie", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void AttachAsModified_WithVersion_WritesEveryColumn_CheckedOnTheVersion()
        {
            using var db = new Db();
            int id;
            using (var seed = db.NewContext())
            {
                var w = new Widget { Name = "W" };
                seed.InsertOnSubmit(w);
                seed.SubmitChanges();
                id = w.WidgetId;
            }

            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var edited = new Widget { WidgetId = id, Name = "Changed", Version = 1 };
            dc.Attach(edited, asModified: true);
            dc.SubmitChanges();

            Assert.Contains("UPDATE [Widget] SET [Name] = @Name WHERE [WidgetId] = @key_WidgetId AND [Version] = @concurrency_Version", log.ToString());
            Assert.Equal(2, edited.Version);

            // A stale version is a conflict.
            using var dc2 = db.NewContext();
            dc2.Attach(new Widget { WidgetId = id, Name = "Stale", Version = 1 }, asModified: true);
            Assert.Throws<ChangeConflictException>(() => dc2.SubmitChanges());
        }

        [Fact]
        public void AttachAsModified_TypeWithCheckedColumnsAndNoVersion_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Throws<InvalidOperationException>(() => dc.Attach(new Customer { CustomerId = 1 }, asModified: true));
        }

        [Fact]
        public void AttachAsModified_TypeWithoutChecks_WritesEveryColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            dc.Attach(new LastWriterCustomer { CustomerId = 2, Name = "Bobby", Region = "North", Active = true, Rank = 7 }, asModified: true);
            dc.SubmitChanges();

            Assert.Contains("SET [Name] = @Name, [Region] = @Region, [Active] = @Active, [Rank] = @Rank WHERE [CustomerId] = @key_CustomerId", log.ToString());

            using var check = db.NewContext();
            var row = check.Find<Customer>(2)!;
            Assert.Equal("Bobby", row.Name);
            Assert.Equal("North", row.Region);
            Assert.True(row.Active);
            Assert.Equal(7, row.Rank);
        }

        [Fact]
        public void AttachWithOriginal_SavesTheDifference_CheckedAgainstTheOriginal()
        {
            using var db = new Db();

            using (var dc = db.NewContext())
            {
                var original = new Customer { CustomerId = 1, Name = "Ann", Region = "East", Active = true, Rank = 1 };
                var current = new Customer { CustomerId = 1, Name = "Annie", Region = "East", Active = true, Rank = 1 };

                var log = new StringWriter();
                dc.Log = log;
                dc.Attach(current, original);
                dc.SubmitChanges();

                Assert.Contains("UPDATE [Customer] SET [Name] = @Name WHERE", log.ToString());
            }

            using (var dc = db.NewContext())
            {
                // The row no longer holds these "original" values: a conflict.
                var original = new Customer { CustomerId = 1, Name = "Ann", Region = "East", Active = true, Rank = 1 };
                var current = new Customer { CustomerId = 1, Name = "Anna", Region = "East", Active = true, Rank = 1 };

                dc.Attach(current, original);
                Assert.Throws<ChangeConflictException>(() => dc.SubmitChanges());
            }

            using var check = db.NewContext();
            Assert.Equal("Annie", check.Find<Customer>(1)!.Name);
        }

        [Fact]
        public void AttachWithOriginal_DifferentKey_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Throws<ArgumentException>(() =>
                dc.Attach(new Customer { CustomerId = 1 }, new Customer { CustomerId = 2 }));
        }

        [Fact]
        public void InsertAllAndDeleteAll_RegisterEveryEntity()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            dc.InsertAllOnSubmit(new[]
            {
                new Customer { Name = "Dee", Active = true },
                new Customer { Name = "Eve", Active = true }
            });
            dc.SubmitChanges();
            Assert.Equal(5, dc.GetTable<Customer>().Count());

            dc.DeleteAllOnSubmit(dc.Where<Customer>(c => c.Name == "Dee" || c.Name == "Eve"));
            dc.SubmitChanges();
            Assert.Equal(3, dc.GetTable<Customer>().Count());
        }

        [Fact]
        public void ReadOnlyContext_RejectsChanges()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            dc.ObjectTrackingEnabled = false;

            Assert.Throws<InvalidOperationException>(() => dc.InsertOnSubmit(new Customer { Name = "Dee" }));
            Assert.Throws<InvalidOperationException>(() => dc.Attach(new Customer { CustomerId = 9 }));
            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
        }

        [Fact]
        public void ObjectTrackingEnabled_CannotChangeAfterAQuery()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            dc.Find<Customer>(1);

            Assert.Throws<InvalidOperationException>(() => { dc.ObjectTrackingEnabled = false; });
        }

        [Fact]
        public void ExecuteCommand_RunsRawSql_WithPositionalParameters()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            int affected = dc.ExecuteCommand("UPDATE Customer SET Region = {0} WHERE Active = {1}", "Central", true);
            Assert.Equal(2, affected);

            dc.ExecuteCommand("UPDATE Customer SET Region = {0} WHERE CustomerId = {1}", null, 2);

            using var check = db.NewContext();
            Assert.Equal("Central", check.Find<Customer>(1)!.Region);
            Assert.Equal("Central", check.Find<Customer>(3)!.Region);
            Assert.Null(check.Find<Customer>(2)!.Region);
        }

        [Fact]
        public void ExecuteCommand_RunsInTheCurrentTransaction()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            dc.BeginTransaction();
            dc.ExecuteCommand("DELETE FROM Customer WHERE CustomerId = {0}", 2);
            dc.Rollback();

            using var check = db.NewContext();
            Assert.NotNull(check.Find<Customer>(2));
        }

        [Fact]
        public void ExecuteQuery_PositionalParameters_ReturnsTrackedEntities()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = dc.ExecuteQuery<Customer>("SELECT * FROM Customer WHERE Region = {0} ORDER BY CustomerId", "East").ToList();

            Assert.Equal(2, rows.Count);
            Assert.Same(rows[0], dc.Find<Customer>(1));
        }

        [Fact]
        public void ColumnName_MapsPropertiesToDifferentlyNamedColumns()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var c = dc.Find<RenamedCustomer>(1)!;
            Assert.Equal("Ann", c.FullName);
            Assert.Equal("East", c.Area);
            Assert.Equal(1, c.Position);

            Assert.Equal(2, dc.Where<RenamedCustomer>(x => x.Area == "East").Count);   // the predicate uses the column name

            var log = new StringWriter();
            dc.Log = log;
            c.FullName = "Annie";
            dc.SubmitChanges();
            Assert.Contains("UPDATE [Customer] SET [Name] = @FullName WHERE [CustomerId] = @key_Id AND [Name] = @concurrency_FullName", log.ToString());

            var added = new RenamedCustomer { FullName = "Dee", Active = true };
            dc.InsertOnSubmit(added);
            dc.SubmitChanges();
            Assert.True(added.Id > 3);

            using var check = db.NewContext();
            Assert.Equal("Annie", check.Find<Customer>(1)!.Name);
            Assert.Equal("Dee", check.Find<Customer>(added.Id)!.Name);
        }

        [Fact]
        public void Identifiers_AreQuoted_SoReservedWordsWork()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var order = new ReservedOrder { Group = "A", Select = 1 };
            dc.InsertOnSubmit(order);
            dc.SubmitChanges();

            order.Select = 2;
            dc.SubmitChanges();

            Assert.Single(dc.Where<ReservedOrder>(o => o.Group == "A" && o.Select == 2));

            dc.DeleteOnSubmit(order);
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Empty(check.GetTable<ReservedOrder>());
        }

        [Fact]
        public void CommandTimeout_IsAppliedToEveryCommand()
        {
            using var db = new Db();
            using var conn = new RecordingConnection(db.Connection);
            using var dc = new TestContext(conn);

            Assert.Equal(30, dc.CommandTimeout);    // the provider's default until set
            conn.Commands.Clear();                  // reading the default made a command of its own

            dc.CommandTimeout = 7;
            dc.Find<Customer>(1)!.Name = "Annie";
            dc.SubmitChanges();

            Assert.NotEmpty(conn.Commands);
            Assert.All(conn.Commands, command => Assert.Equal(7, command.CommandTimeout));
        }

        [Fact]
        public void GetChangeSet_ListsWhatSubmitChangesWouldSend()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            dc.Find<Customer>(1)!.Name = "Annie";
            dc.InsertOnSubmit(new Customer { Name = "Dee", Active = true });
            dc.DeleteOnSubmit(dc.Find<Customer>(2)!);
            dc.Find<Team>(1)!.Players.Add(new Player { Name = "New" });    // found by reachability

            var changes = dc.GetChangeSet();

            Assert.Equal(2, changes.Inserts.Count);
            Assert.Single(changes.Updates);
            Assert.Single(changes.Deletes);
            Assert.Equal("{Inserts: 2, Deletes: 1, Updates: 1}", changes.ToString());

            using var check = db.NewContext();
            Assert.Equal("Ann", check.Find<Customer>(1)!.Name);   // nothing was sent
        }

        [Fact]
        public void ExecuteQuery_NonEntityType_MapsColumnsByName()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = dc.ExecuteQuery<CustomerSummary>("SELECT Name, Rank FROM Customer ORDER BY CustomerId").ToList();

            Assert.Equal(3, rows.Count);
            Assert.Equal("Ann", rows[0].Name);
            Assert.Equal(1, rows[0].Rank);
            Assert.Null(rows[1].Rank);
            Assert.Equal("untouched", rows[2].Unused);
        }

        [Fact]
        public void ExecuteQuery_ScalarType_ReturnsTheFirstColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var names = dc.ExecuteQuery<string>("SELECT Name FROM Customer WHERE Active = {0} ORDER BY CustomerId", true).ToList();
            Assert.Equal(new[] { "Ann", "Cy" }, names);

            Assert.Equal(3, dc.ExecuteQuery<int>("SELECT COUNT(*) FROM Customer").Single());
            Assert.Equal(new int?[] { 1, null, 3 }, dc.ExecuteQuery<int?>("SELECT Rank FROM Customer ORDER BY CustomerId").ToArray());
        }

        // ------------------------------------------------------------ composite foreign keys

        [Fact]
        public void CompositeForeignKey_NewParentReachableFromNewChild_IsInsertedFirstAndKeyCopied()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var shelf = new Shelf { Aisle = 3, Bay = 4, Label = "C4" };
            var bin = new Bin { Name = "Screws", Shelf = shelf };

            dc.InsertOnSubmit(bin);
            dc.SubmitChanges();     // the FK constraint fails unless the shelf goes in first

            Assert.Equal(3, bin.ShelfAisle);
            Assert.Equal(4, bin.ShelfBay);

            using var check = db.NewContext();
            var saved = check.Find<Bin>(bin.BinId)!;
            Assert.Equal(3, saved.ShelfAisle);
            Assert.Equal(4, saved.ShelfBay);
            Assert.Equal("C4", check.Find<Shelf>(3, 4)!.Label);
        }

        [Fact]
        public void CompositeForeignKey_NavigationToSavedParent_CopiesBothKeyColumns()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var shelf = dc.Find<Shelf>(1, 1)!;
            var bin = new Bin { Name = "Nuts", Shelf = shelf };

            dc.InsertOnSubmit(bin);
            dc.SubmitChanges();

            Assert.Equal(1, bin.ShelfAisle);
            Assert.Equal(1, bin.ShelfBay);
        }

        [Fact]
        public void CompositeForeignKey_DeleteParentRegisteredFirst_DeletesChildFirst()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var shelf = dc.Find<Shelf>(1, 1)!;
            var bins = dc.Where<Bin>(x => x.ShelfAisle == 1 && x.ShelfBay == 1);

            dc.DeleteOnSubmit(shelf);
            dc.DeleteAllOnSubmit(bins);
            dc.SubmitChanges();     // the FK constraint fails unless the bin goes first

            using var check = db.NewContext();
            Assert.Null(check.Find<Shelf>(1, 1));
            Assert.Equal(0L, check.ExecuteScalar<long>("SELECT COUNT(*) FROM Bin"));
        }

        [Fact]
        public void CompositeForeignKey_ChildChangedToAnotherParent_IsResolvedThroughBothColumns()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var newShelf = new Shelf { Aisle = 2, Bay = 7, Label = "B7" };
            var bin = dc.Where<Bin>(x => x.Name == "Bolts").Single();

            bin.Shelf = newShelf;
            dc.InsertOnSubmit(newShelf);
            dc.SubmitChanges();

            Assert.Equal(2, bin.ShelfAisle);
            Assert.Equal(7, bin.ShelfBay);

            using var check = db.NewContext();
            var saved = check.Where<Bin>(x => x.Name == "Bolts").Single();
            Assert.Equal(2, saved.ShelfAisle);
            Assert.Equal(7, saved.ShelfBay);
        }

        // ------------------------------------------------------------ stored procedures

        private static System.Data.DataTable CustomerRows(params (int Id, string Name)[] rows)
        {
            var table = new System.Data.DataTable();
            table.Columns.Add("CustomerId", typeof(int));
            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Region", typeof(string));
            table.Columns.Add("Active", typeof(bool));
            table.Columns.Add("Rank", typeof(int));

            foreach (var (id, name) in rows)
                table.Rows.Add(id, name, "East", true, DBNull.Value);

            return table;
        }

        [Fact]
        public void ExecuteSproc_ReturnsRowsReturnValueAndOutputParameter()
        {
            var conn = new ScriptedConnection { ReturnValue = 7 };
            conn.ResultSets.Add(CustomerRows((1, "Ann"), (3, "Cy")));
            conn.OutputValues["@Count"] = 2;

            using var dc = new TestContext(conn);

            var count = new OutputParameter<int>();
            using var result = dc.ExecuteSproc<Customer>("GetCustomers", new { Region = "East", Count = count });

            Assert.Equal(new[] { "Ann", "Cy" }, result.Select(x => x.Name).ToArray());
            Assert.Equal(7, Convert.ToInt32(result.ReturnValue));
            Assert.Equal(2, count.Value);

            var cmd = Assert.Single(conn.Commands);
            Assert.Equal(System.Data.CommandType.StoredProcedure, cmd.CommandType);
            Assert.Equal("GetCustomers", cmd.CommandText);

            var output = cmd.Parameters["@Count"];
            Assert.Equal(System.Data.ParameterDirection.Output, output.Direction);
            Assert.Equal(System.Data.DbType.Int32, output.DbType);
            Assert.Equal(System.Data.ParameterDirection.ReturnValue, cmd.Parameters["@RETURN_VALUE"].Direction);
            Assert.Equal("East", cmd.SentValues["@Region"]);

            // The rows are tracked like any other query's.
            Assert.Same(result.First(), dc.Find<Customer>(1));
        }

        [Fact]
        public void ExecuteNonQuery_InputOutputParameter_SendsAndReceivesValue_AndReturnsReturnValue()
        {
            var conn = new ScriptedConnection { ReturnValue = 3 };
            conn.OutputValues["@Value"] = 6;

            using var dc = new TestContext(conn);

            var value = new OutputParameter<int>(5);
            int returned = dc.ExecuteNonQuery("Bump", new { Value = value });

            Assert.Equal(3, returned);
            Assert.Equal(6, value.Value);

            var cmd = Assert.Single(conn.Commands);
            Assert.Equal(5, cmd.SentValues["@Value"]);
            Assert.Equal(System.Data.ParameterDirection.InputOutput, cmd.Parameters["@Value"].Direction);
        }

        [Fact]
        public void ExecuteNonQuery_NoReturnValue_ReturnsZero()
        {
            var conn = new ScriptedConnection();
            using var dc = new TestContext(conn);

            Assert.Equal(0, dc.ExecuteNonQuery("DoNothing"));
        }

        [Fact]
        public void OutputParameter_String_IsSentWithMaxSize()
        {
            var conn = new ScriptedConnection();
            conn.OutputValues["@Message"] = "done";

            using var dc = new TestContext(conn);

            var message = new OutputParameter<string?>();
            var nullable = new OutputParameter<int?>();
            dc.ExecuteNonQuery("Report", new { Message = message, Missing = nullable });

            Assert.Equal("done", message.Value);
            Assert.Null(nullable.Value);    // no value came back: DBNull becomes null

            var parameter = Assert.Single(conn.Commands).Parameters["@Message"];
            Assert.Equal(System.Data.DbType.String, parameter.DbType);
            Assert.Equal(-1, parameter.Size);
        }

        [Fact]
        public void ExecuteSprocMultiple_ReadsEachResultSetInOrder()
        {
            var conn = new ScriptedConnection { ReturnValue = 9 };
            conn.ResultSets.Add(CustomerRows((1, "Ann"), (2, "Bob")));

            var summaries = new System.Data.DataTable();
            summaries.Columns.Add("Name", typeof(string));
            summaries.Columns.Add("Rank", typeof(int));
            summaries.Rows.Add("East", 2);
            conn.ResultSets.Add(summaries);

            using var dc = new TestContext(conn);

            using var results = dc.ExecuteSprocMultiple("CustomersAndSummary", new { Region = "East" });

            var customers = results.GetResult<Customer>().ToList();
            var summary = Assert.Single(results.GetResult<CustomerSummary>());

            Assert.Equal(new[] { "Ann", "Bob" }, customers.Select(x => x.Name).ToArray());
            Assert.Equal("East", summary.Name);
            Assert.Equal(2, summary.Rank);
            Assert.Equal(9, Convert.ToInt32(results.ReturnValue));
            Assert.Throws<InvalidOperationException>(() => results.GetResult<Customer>());

            // Entities from a result set are tracked.
            Assert.Same(customers[0], dc.Find<Customer>(1));
            Assert.Equal(System.Data.ConnectionState.Closed, conn.State);
        }

        // ------------------------------------------------------------ inheritance

        [Fact]
        public void Inheritance_RootQuery_LoadsEachRowAsItsMappedClass()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var animals = dc.GetTable<Animal>().ToDictionary(x => x.Name);

            Assert.Equal(4, animals.Count);
            Assert.IsType<Cat>(animals["Tom"]);
            Assert.IsType<Dog>(animals["Rex"]);
            Assert.IsType<Animal>(animals["Generic"]);
            Assert.IsType<Animal>(animals["Mystery"]);   // unknown code: the default class

            Assert.Equal(9, ((Cat)animals["Tom"]).Lives);
            Assert.True(((Dog)animals["Rex"]).CanFetch);
        }

        [Fact]
        public void Inheritance_DerivedQuery_ReturnsOnlyThatClass()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var cats = dc.GetTable<Cat>().ToList();
            var dogs = dc.Where<Dog>(x => x.Name.StartsWith("R"));

            Assert.Equal("Tom", Assert.Single(cats).Name);
            Assert.Equal("Rex", Assert.Single(dogs).Name);
            Assert.Empty(dc.Where<Dog>(x => x.Name == "Tom"));
        }

        [Fact]
        public void Inheritance_Find_SharesIdentityAcrossTheHierarchy()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var tomId = dc.ExecuteScalar<int>("SELECT AnimalId FROM Animal WHERE Name = 'Tom'");

            var asAnimal = dc.Find<Animal>(tomId);
            var asCat = dc.Find<Cat>(tomId);

            Assert.IsType<Cat>(asAnimal);
            Assert.Same(asAnimal, asCat);
            Assert.Null(dc.Find<Dog>(tomId));
        }

        [Fact]
        public void Inheritance_Insert_SetsDiscriminatorAndWritesDerivedColumns()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var cat = new Cat { Name = "Felix", Lives = 7 };
            var dog = new Dog { Name = "Fido", CanFetch = false, Kind = "wrong" };

            dc.InsertOnSubmit(cat);
            dc.InsertOnSubmit(dog);
            dc.SubmitChanges();

            Assert.Equal("C", cat.Kind);
            Assert.Equal("D", dog.Kind);

            using var check = db.NewContext();
            var felix = Assert.IsType<Cat>(check.Find<Animal>(cat.AnimalId));
            Assert.Equal(7, felix.Lives);
            var fido = Assert.IsType<Dog>(check.Find<Animal>(dog.AnimalId));
            Assert.False(fido.CanFetch);
        }

        [Fact]
        public void Inheritance_UpdateAndDeleteOfDerivedClass_UseRootTable()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var tom = dc.GetTable<Cat>().Single();
            var rex = dc.GetTable<Dog>().Single();

            tom.Lives = 8;
            dc.DeleteOnSubmit(rex);
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal(8, check.GetTable<Cat>().Single().Lives);
            Assert.Empty(check.GetTable<Dog>());
        }

        // ------------------------------------------------------------ queryable tables

        /// <summary>The number of SELECT statements written to a context's log.</summary>
        private static int Selects(StringWriter log) =>
            log.ToString().Split('\n').Count(line => line.StartsWith("SELECT", StringComparison.Ordinal));

        [Fact]
        public void Table_IsDeferred_AndRunsAgainEachTimeItIsEnumerated()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var active = dc.GetTable<Customer>().Where(c => c.Active);
            Assert.Equal(0, Selects(log));

            Assert.Equal(2, active.ToList().Count);

            using (var other = db.NewContext())
                other.ExecuteCommand("INSERT INTO Customer (Name, Region, Active, Rank) VALUES ('Dee', 'North', 1, NULL)");

            Assert.Equal(3, active.ToList().Count);
            Assert.Equal(2, Selects(log));
        }

        [Fact]
        public void Table_WhereOrderBySkipTake_RunInTheDatabase()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var page = dc.GetTable<Customer>()
                .Where(c => c.Region == "East" || c.Region == "West")
                .OrderByDescending(c => c.Name)
                .Skip(1)
                .Take(1);

            using (var cmd = dc.GetCommand(page))
            {
                Assert.Contains("WHERE", cmd.CommandText);
                Assert.Contains("ORDER BY [t0].[Name] DESC", cmd.CommandText);
                Assert.Contains("LIMIT 1 OFFSET 1", cmd.CommandText);
                Assert.Equal(2, cmd.Parameters.Count);
            }

            Assert.Equal("Bob", Assert.Single(page).Name);   // Cy, Bob, Ann: skip Cy, take Bob
            Assert.StartsWith("SELECT", page.ToString());
        }

        [Fact]
        public void Table_ThenBy_And_CapturedValues()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var names = dc.GetTable<Customer>().OrderBy(c => c.Region).ThenByDescending(c => c.Name).Select(c => c.Name).ToList();
            Assert.Equal(new[] { "Cy", "Ann", "Bob" }, names);

            // A second OrderBy leads; its ThenBy comes before the earlier ordering.
            var reordered = dc.GetTable<Customer>()
                .OrderBy(c => c.Name)
                .OrderBy(c => c.Active)
                .ThenByDescending(c => c.CustomerId)
                .Select(c => c.Name)
                .ToList();
            Assert.Equal(new[] { "Bob", "Cy", "Ann" }, reordered);

            var ids = new List<int> { 1, 3 };
            var picked = dc.GetTable<Customer>().Where(c => ids.Contains(c.CustomerId)).OrderBy(c => c.CustomerId).Select(c => c.Name).ToList();
            Assert.Equal(new[] { "Ann", "Cy" }, picked);
        }

        [Fact]
        public void Table_TerminalOperators_RunInTheDatabase()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal(3, customers.Count());
            Assert.Equal(2, customers.Count(c => c.Active));
            Assert.Equal(3L, customers.LongCount());
            Assert.True(customers.Any(c => c.Region == "West"));
            Assert.False(customers.Any(c => c.Region == "North"));
            Assert.True(customers.All(c => c.Name != ""));
            Assert.False(customers.All(c => c.Active));

            Assert.Equal("Ann", customers.OrderBy(c => c.CustomerId).First().Name);
            Assert.Null(customers.FirstOrDefault(c => c.Region == "North"));
            Assert.Equal("Bob", customers.Single(c => c.Region == "West").Name);
            Assert.Throws<InvalidOperationException>(() => customers.Single(c => c.Region == "East"));

            Assert.Equal(4, customers.Sum(c => c.Rank));
            Assert.Equal(1, customers.Min(c => c.Rank));
            Assert.Equal(3, customers.Max(c => c.CustomerId));
            Assert.Equal(2.0, customers.Average(c => c.CustomerId));
        }

        [Fact]
        public void Table_AggregateOfNoRows_ThrowsForNonNullableResult()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var none = dc.GetTable<Customer>().Where(c => c.Region == "North");

            Assert.Throws<InvalidOperationException>(() => none.Sum(c => c.CustomerId));
            Assert.Null(none.Sum(c => (int?)c.CustomerId));
            Assert.Equal(0, none.Count());
        }

        [Fact]
        public void Table_CountAndAny_HonourPaging()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>().OrderBy(c => c.CustomerId);

            Assert.Equal(2, customers.Take(2).Count());
            Assert.Equal(1, customers.Skip(2).Count());
            Assert.False(customers.Skip(3).Any());
            Assert.Equal(3, customers.Take(2).Sum(c => c.CustomerId));   // 1 + 2
        }

        [Fact]
        public void Table_Projection_ReadsColumnsFromTheDatabase_AndEntitiesFromTheIdentityMap()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ann = dc.Find<Customer>(1)!;
            ann.Name = "Changed";

            var names = dc.GetTable<Customer>().OrderBy(c => c.CustomerId).Select(c => c.Name).ToList();
            Assert.Equal(new[] { "Ann", "Bob", "Cy" }, names);   // what the database holds

            var pair = dc.GetTable<Customer>().Where(c => c.CustomerId == 1).Select(c => new { Customer = c, c.Name }).Single();
            Assert.Same(ann, pair.Customer);
            Assert.Equal("Ann", pair.Name);
        }

        [Fact]
        public void Table_Projection_RunsTheRestInMemory()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var row = dc.GetTable<Player>()
                .Select(p => new { Upper = p.Name.ToUpper(), TeamName = p.Team!.Name, p.TeamId })
                .Single();

            Assert.Equal("OLD", row.Upper);
            Assert.Equal("Blues", row.TeamName);
            Assert.Equal(1, row.TeamId);
        }

        [Fact]
        public void Table_Projection_NullIntoNonNullableValue_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            // Bob's Rank is NULL, which an int cannot hold.
            Assert.Throws<InvalidOperationException>(() => dc.GetTable<StrictCustomer>().Select(c => c.Rank).ToList());
            Assert.Equal(new int?[] { 1, null, 3 }, dc.GetTable<Customer>().OrderBy(c => c.CustomerId).Select(c => c.Rank).ToArray());
        }

        [Fact]
        public void Table_Distinct()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var regions = dc.GetTable<Customer>().Select(c => c.Region).Distinct().OrderBy(r => r).ToList();
            Assert.Equal(new[] { "East", "West" }, regions);
            Assert.Equal(2, dc.GetTable<Customer>().Select(c => c.Region).Distinct().Count());
        }

        [Fact]
        public void Table_Join_WithConditionOrderingAndProjection()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO OrderHeader (CustomerId, Total) VALUES (1, 10), (2, 20), (3, 30)");

            using var dc = db.NewContext();

            var query = from o in dc.GetTable<OrderHeader>()
                        join c in dc.GetTable<Customer>() on o.CustomerId equals (int?)c.CustomerId
                        where c.Region == "East"
                        orderby o.Total descending
                        select new { c.Name, o.Total };

            var rows = query.ToList();
            Assert.Equal(new[] { "Cy", "Ann" }, rows.Select(r => r.Name).ToArray());
            Assert.Equal(30m, rows[0].Total);

            using var cmd = dc.GetCommand(query);
            Assert.Contains("INNER JOIN", cmd.CommandText);
        }

        [Fact]
        public void Table_Join_ReturningEntities_TracksThem()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var query = from s in dc.GetTable<Staff>()
                        join d in dc.GetTable<Dept>() on s.DeptId equals d.DeptId
                        where s.Name == "Kim"
                        select new { s, d };

            var row = query.Single();
            Assert.Same(row.d, dc.Find<Dept>(1));
            Assert.Same(row.s, dc.GetTable<Staff>().Single(x => x.Name == "Kim"));
        }

        [Fact]
        public void Table_Join_OnCompositeKey()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var query = from b in dc.GetTable<Bin>()
                        join s in dc.GetTable<Shelf>()
                            on new { A = b.ShelfAisle, B = b.ShelfBay } equals new { A = (int?)s.Aisle, B = (int?)s.Bay }
                        select new { b.Name, s.Label };

            var row = Assert.Single(query.ToList());
            Assert.Equal("Bolts", row.Name);
            Assert.Equal("A1", row.Label);
        }

        [Fact]
        public void Table_SelectManyOverAnotherTable_IsACrossJoin()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var query = from s in dc.GetTable<Staff>()
                        from d in dc.GetTable<Dept>()
                        where s.DeptId == d.DeptId && s.Name == "Kim"
                        select new { Staff = s.Name, Dept = d.Name };

            var row = Assert.Single(query.ToList());
            Assert.Equal("Ops", row.Dept);

            using var cmd = dc.GetCommand(query);
            Assert.Contains("CROSS JOIN", cmd.CommandText);
        }

        [Fact]
        public void Table_Inheritance_FiltersDerivedClasses()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Equal(new[] { "Tom" }, dc.GetTable<Cat>().Where(c => c.Lives > 5).Select(c => c.Name).ToArray());
            Assert.Equal(1, dc.GetTable<Dog>().Count());
            Assert.Equal(4, dc.GetTable<Animal>().Count());
            Assert.IsType<Dog>(dc.GetTable<Animal>().Single(a => a.Name == "Rex"));
        }

        [Fact]
        public void Table_UntranslatableQueries_Throw()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Throws<NotSupportedException>(() => customers.Where(c => c.Name.GetHashCode() == 1).ToList());
            Assert.Throws<NotSupportedException>(() => customers.Last());
            Assert.Throws<NotSupportedException>(() => customers.Select(c => c.Name).Aggregate((a, b) => a + b));
            Assert.Throws<NotSupportedException>(() => customers.Where(c => c.Region!.Normalize() == "EAST").ToList());

            // AsEnumerable continues in memory.
            Assert.Single(customers.Where(c => c.Active).AsEnumerable().Where(c => c.Name.GetHashCode() == "Ann".GetHashCode()));
        }

        // ------------------------------------------------------------ deferred loading and load options

        [Fact]
        public void DeferredLoadingDisabled_NavigationPropertiesLoadNothing()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            dc.DeferredLoadingEnabled = false;

            var player = dc.Find<Player>(1)!;
            Assert.Null(player.Team);
            Assert.Null(player.DataContext);

            var team = dc.Find<Team>(1)!;
            Assert.Empty(team.Players);

            // The entities are still tracked and saved as usual.
            team.Name = "Reds";
            dc.SubmitChanges();
            using var check = db.NewContext();
            Assert.Equal("Reds", check.Find<Team>(1)!.Name);
        }

        [Fact]
        public void DeferredLoading_FollowsObjectTracking_AndIsFixedOnceQueried()
        {
            using var db = new Db();

            using (var dc = db.NewContext())
            {
                Assert.True(dc.DeferredLoadingEnabled);
                dc.ObjectTrackingEnabled = false;
                Assert.False(dc.DeferredLoadingEnabled);
                Assert.Throws<InvalidOperationException>(() => dc.DeferredLoadingEnabled = true);
            }

            using (var dc = db.NewContext())
            {
                dc.Find<Customer>(1);
                Assert.Throws<InvalidOperationException>(() => dc.DeferredLoadingEnabled = false);
            }
        }

        [Fact]
        public void LoadWith_Collection_LoadsTheChildrenOfEveryParentInOneQuery()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO Team (Name) VALUES ('Greens'); INSERT INTO Player (TeamId, Name) VALUES (1, 'New'), (2, 'Green')");

            using var dc = db.NewContext();
            var options = new DataLoadOptions();
            options.LoadWith<Team>(t => t.Players);
            dc.LoadOptions = options;
            dc.DeferredLoadingEnabled = false;
            var log = new StringWriter();
            dc.Log = log;

            var teams = dc.GetTable<Team>().OrderBy(t => t.TeamId).ToList();

            Assert.Equal(new[] { "New", "Old" }, teams[0].Players.Select(p => p.Name).OrderBy(n => n).ToArray());
            Assert.Equal(new[] { "Green" }, teams[1].Players.Select(p => p.Name).ToArray());
            Assert.Equal(2, Selects(log));   // the teams, then every team's players together
        }

        [Fact]
        public void LoadWith_Reference_LoadsTheParentWithTheChild()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var options = new DataLoadOptions();
            options.LoadWith<Player>(p => p.Team);
            dc.LoadOptions = options;
            dc.DeferredLoadingEnabled = false;

            var player = dc.Find<Player>(1)!;

            Assert.Equal("Blues", player.Team!.Name);
            Assert.Same(player.Team, dc.Find<Team>(1));
            Assert.False(dc.GetChangeSet().Updates.Any());   // loading changed nothing
        }

        [Fact]
        public void LoadWith_CompositeForeignKeyReference()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var options = new DataLoadOptions();
            options.LoadWith<Bin>(b => b.Shelf);
            dc.LoadOptions = options;
            dc.DeferredLoadingEnabled = false;

            var bin = dc.GetTable<Bin>().Single();
            Assert.Equal("A1", bin.Shelf!.Label);
        }

        [Fact]
        public void AssociateWith_FiltersAndOrdersALoadedCollection()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO Player (TeamId, Name) VALUES (1, 'Zed'), (1, 'Amy')");

            using var dc = db.NewContext();
            var options = new DataLoadOptions();
            options.LoadWith<Team>(t => t.Players);
            options.AssociateWith<Team>(t => t.Players.Where(p => p.Name != "Old").OrderBy(p => p.Name));
            dc.LoadOptions = options;

            var team = dc.Find<Team>(1)!;

            Assert.Equal(new[] { "Amy", "Zed" }, team.Players.Select(p => p.Name).ToArray());
        }

        [Fact]
        public void LoadOptions_Rules()
        {
            var options = new DataLoadOptions();

            Assert.Throws<InvalidOperationException>(() => options.LoadWith<Customer>(c => c.Name));      // not a relationship
            Assert.Throws<InvalidOperationException>(() => options.LoadWith<Node>(n => n.Parent));        // refers to itself
            Assert.Throws<InvalidOperationException>(() => options.AssociateWith<Team>(t => t.Players));  // nothing applied

            options.LoadWith<Team>(t => t.Players);
            Assert.Throws<InvalidOperationException>(() => options.LoadWith<Player>(p => p.Team));        // a cycle

            using var db = new Db();
            using var dc = db.NewContext();
            dc.LoadOptions = options;
            Assert.Throws<InvalidOperationException>(() => options.LoadWith<Bin>(b => b.Shelf));          // in use

            dc.Find<Customer>(1);
            Assert.Throws<InvalidOperationException>(() => dc.LoadOptions = new DataLoadOptions());       // after a query
        }

        // ------------------------------------------------------------ navigation properties and expressions in queries

        [Fact]
        public void Query_ReferenceNavigation_InConditionsOrderingAndProjections()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO OrderHeader (CustomerId, Total) VALUES (1, 10), (3, 30), (NULL, 5)");

            using var dc = db.NewContext();

            var rows = dc.GetTable<OrderHeader>()
                .Where(o => o.Customer!.Region == "East")
                .OrderByDescending(o => o.Customer!.Name)
                .Select(o => new { o.Total, Name = o.Customer!.Name })
                .ToList();

            Assert.Equal(new[] { "Cy", "Ann" }, rows.Select(r => r.Name).ToArray());
            Assert.Equal(30m, rows[0].Total);

            // One join, however often the navigation property is used.
            var query = dc.GetTable<OrderHeader>().Where(o => o.Customer!.Region == "East").OrderBy(o => o.Customer!.Name);
            using var cmd = dc.GetCommand(query);
            Assert.Contains("LEFT OUTER JOIN", cmd.CommandText);
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(cmd.CommandText, "JOIN").Count);
        }

        [Fact]
        public void Query_ReferenceNavigation_ReadsTheEntity_OrNullWhenThereIsNone()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO OrderHeader (CustomerId, Total) VALUES (1, 10), (NULL, 5)");

            using var dc = db.NewContext();

            var rows = dc.GetTable<OrderHeader>().OrderBy(o => o.Total).Select(o => new { o.Total, o.Customer }).ToList();
            Assert.Null(rows[0].Customer);
            Assert.Same(dc.Find<Customer>(1), rows[1].Customer);

            Assert.Equal(1, dc.GetTable<OrderHeader>().Count(o => o.Customer == null));

            var ann = dc.Find<Customer>(1)!;
            Assert.Equal(10m, dc.GetTable<OrderHeader>().Single(o => o.Customer == ann).Total);
        }

        [Fact]
        public void Query_CollectionNavigation_AnyAllAndCountInConditions()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO Team (Name) VALUES ('Empty'); INSERT INTO Player (TeamId, Name) VALUES (1, 'New')");

            using var dc = db.NewContext();
            var teams = dc.GetTable<Team>();

            Assert.Equal(new[] { "Blues" }, teams.Where(t => t.Players.Any()).Select(t => t.Name).ToArray());
            Assert.Equal(new[] { "Empty" }, teams.Where(t => !t.Players.Any()).Select(t => t.Name).ToArray());
            Assert.Equal(new[] { "Blues" }, teams.Where(t => t.Players.Any(p => p.Name == "New")).Select(t => t.Name).ToArray());
            Assert.Equal(new[] { "Blues" }, teams.Where(t => t.Players.Count() == 2).Select(t => t.Name).ToArray());
            Assert.Equal(new[] { "Blues" }, teams.Where(t => t.Players.Count > 1).Select(t => t.Name).ToArray());
            Assert.Equal(2, teams.Count(t => t.Players.All(p => p.Name != "Nobody")));   // an empty team passes All too
        }

        [Fact]
        public void Query_CollectionAggregatesInAProjection_RunAsOneStatement()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO Player (TeamId, Name) VALUES (1, 'New')");

            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var row = dc.GetTable<Team>()
                .Select(t => new
                {
                    t.Name,
                    Players = t.Players.Count(),
                    HasNew = t.Players.Any(p => p.Name == "New"),
                    Longest = t.Players.Max(p => p.Name.Length),
                })
                .Single();

            Assert.Equal(2, row.Players);
            Assert.True(row.HasNew);
            Assert.Equal(3, row.Longest);
            Assert.Equal(1, Selects(log));   // subqueries, not a query per team
        }

        [Fact]
        public void Query_SelectManyOverACollection_IsAnInnerJoin()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO Player (TeamId, Name) VALUES (1, 'New')");

            using var dc = db.NewContext();

            var rows = (from t in dc.GetTable<Team>()
                        from p in t.Players
                        where p.Name != "Old"
                        select new { Team = t.Name, Player = p.Name }).ToList();

            var row = Assert.Single(rows);
            Assert.Equal("Blues", row.Team);
            Assert.Equal("New", row.Player);
        }

        [Fact]
        public void Query_SubqueryOverAnotherTable()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO OrderHeader (CustomerId, Total) VALUES (1, 10), (3, 30)");

            using var dc = db.NewContext();

            var names = dc.GetTable<Customer>()
                .Where(c => dc.GetTable<OrderHeader>().Any(o => o.CustomerId == c.CustomerId && o.Total > 15))
                .Select(c => c.Name)
                .ToList();

            Assert.Equal(new[] { "Cy" }, names);
        }

        [Fact]
        public void Query_SelectManyOverAQueryOnTheOuterRow_IsANarrowedCrossJoin()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO OrderHeader (CustomerId, Total) VALUES (1, 10), (3, 30)");

            using var dc = db.NewContext();

            var rows = (from c in dc.GetTable<Customer>()
                        from o in dc.GetTable<OrderHeader>().Where(o => o.CustomerId == c.CustomerId)
                        orderby o.Total
                        select new { c.Name, o.Total }).ToList();

            Assert.Equal(new[] { "Ann", "Cy" }, rows.Select(r => r.Name).ToArray());
        }

        [Fact]
        public void Query_DistinctOverAComputedValue_IsComputedInSql()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var lengths = dc.GetTable<Customer>().Select(c => c.Name.Length).Distinct().OrderBy(l => l).ToList();

            Assert.Equal(new[] { 2, 3 }, lengths);
            Assert.Equal(2, dc.GetTable<Customer>().Select(c => c.Name.Length).Distinct().Count());
        }

        [Fact]
        public void Query_ArithmeticStringAndConditionalExpressions()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var c = dc.GetTable<Customer>();

            string[] Names(IQueryable<Customer> q) => q.OrderBy(x => x.CustomerId).Select(x => x.Name).ToArray();

            Assert.Equal(new[] { "Bob", "Cy" }, Names(c.Where(x => x.CustomerId * 2 > 3)));
            Assert.Equal(new[] { "Ann" }, Names(c.Where(x => x.Name.ToUpper() == "ANN")));
            Assert.Equal(new[] { "Ann", "Bob" }, Names(c.Where(x => x.Name.Length == 3)));
            Assert.Equal(new[] { "Ann" }, Names(c.Where(x => x.Name.Substring(0, 2) == "An")));
            Assert.Equal(new[] { "Cy" }, Names(c.Where(x => x.Name.IndexOf("y") == 1)));
            Assert.Equal(new[] { "Bob" }, Names(c.Where(x => x.Name + "!" == "Bob!")));
            Assert.Equal(new[] { "Bob" }, Names(c.Where(x => (x.Rank ?? 0) == 0)));
            Assert.Equal(new[] { "Bob" }, Names(c.Where(x => (x.Active ? 1 : 0) == 0)));
            Assert.Equal(new[] { "Ann" }, Names(c.Where(x => Math.Abs(x.CustomerId - 3) == 2)));
            Assert.Equal(new[] { "Bob", "Cy" }, Names(c.Where(x => string.Compare(x.Name, "B") > 0)));
            Assert.Equal(new[] { "Cy" }, Names(c.Where(x => x.Name.Equals("Cy"))));
            Assert.Equal(new[] { "Ann", "Cy" }, Names(c.Where(x => x.Rank.HasValue)));
            Assert.Equal(new[] { "Bob" }, Names(c.Where(x => SqlMethods.Like(x.Name, "B%"))));
        }

        [Fact]
        public void Query_OrderingAndAggregatesOverExpressions()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var c = dc.GetTable<Customer>();

            Assert.Equal(new[] { "Cy", "Ann", "Bob" }, c.OrderBy(x => x.Name.Length).ThenBy(x => x.Name).Select(x => x.Name).ToArray());
            Assert.Equal(new[] { "Bob", "Ann", "Cy" }, c.OrderBy(x => x.Rank == null ? 0 : 1).ThenBy(x => x.CustomerId).Select(x => x.Name).ToArray());
            Assert.Equal(60, c.Sum(x => x.CustomerId * 10));
        }

        [Fact]
        public void Query_DateFunctions()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var meetings = dc.GetTable<Meeting>();

            Assert.Equal(new[] { "Launch" }, meetings.Where(m => m.StartsOn.Year == 2026 && m.StartsOn.Month == 3).Select(m => m.Name).ToArray());
            Assert.Equal(new[] { "Review" }, meetings.Where(m => m.StartsOn.AddDays(10) > new DateTime(2026, 7, 5)).Select(m => m.Name).ToArray());
            Assert.Equal(new[] { "Launch" }, meetings.Where(m => m.StartsOn.Date == new DateTime(2026, 3, 15)).Select(m => m.Name).ToArray());
        }

        [Fact]
        public void Query_CastToADerivedClass_ReadsItsColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Equal(new[] { "Tom" }, dc.GetTable<Animal>().Where(a => ((Cat)a).Lives > 5).Select(a => a.Name).ToArray());
        }

        [Fact]
        public void Where_OnTheContext_UsesTheSameTranslation()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Equal("Old", Assert.Single(dc.Where<Player>(p => p.Team!.Name == "Blues")).Name);
        }

        // ------------------------------------------------------------ GroupBy, left joins, set operations, OfType

        /// <summary>Adds orders 1 (10), 1 (20) and 3 (30): Ann has two, Bob none, Cy one.</summary>
        private static void SeedOrders(Db db)
        {
            using var seed = db.NewContext();
            seed.ExecuteCommand("INSERT INTO OrderHeader (CustomerId, Total) VALUES (1, 10), (1, 20), (3, 30)");
        }

        [Fact]
        public void GroupBy_KeyAndAggregates_RunAsGroupBy()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var rows = dc.GetTable<Customer>()
                .GroupBy(c => c.Region)
                .Select(g => new { Region = g.Key, Count = g.Count(), Top = g.Max(c => c.Rank), Active = g.Count(c => c.Active) })
                .OrderBy(x => x.Region)
                .ToList();

            Assert.Equal(2, rows.Count);
            Assert.Equal("East", rows[0].Region);
            Assert.Equal(2, rows[0].Count);
            Assert.Equal(3, rows[0].Top);
            Assert.Equal(2, rows[0].Active);
            Assert.Equal("West", rows[1].Region);
            Assert.Null(rows[1].Top);
            Assert.Equal(0, rows[1].Active);

            var query = dc.GetTable<Customer>().GroupBy(c => c.Region).Select(g => new { g.Key, N = g.Count() });
            using var cmd = dc.GetCommand(query);
            Assert.Contains("GROUP BY", cmd.CommandText);
        }

        [Fact]
        public void GroupBy_HavingCompositeKeyAndCount()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal(new[] { "East" }, customers.GroupBy(c => c.Region).Where(g => g.Count() > 1).Select(g => g.Key).ToArray());
            Assert.Equal(2, customers.GroupBy(c => new { c.Region, c.Active }).Count());
            Assert.Equal(2, customers.GroupBy(c => new { c.Region, c.Active }).Select(g => g.Key.Region).Count());

            // A computed key: the SELECT reads the same expression the GROUP BY holds.
            var byLength = customers.GroupBy(c => c.Name.Length).Select(g => new { g.Key, N = g.Count() }).OrderBy(x => x.Key).ToList();
            Assert.Equal(new[] { 2, 3 }, byLength.Select(x => x.Key).ToArray());
            Assert.Equal(new[] { 1, 2 }, byLength.Select(x => x.N).ToArray());

            var byResult = customers.GroupBy(c => c.Region, (region, members) => new { region, n = members.Count() })
                .OrderBy(x => x.region)
                .ToList();
            Assert.Equal(new[] { 2, 1 }, byResult.Select(x => x.n).ToArray());
        }

        [Fact]
        public void GroupBy_ThroughNavigation_WithFilteredAggregates()
        {
            using var db = new Db();
            SeedOrders(db);
            using var dc = db.NewContext();

            var rows = dc.GetTable<OrderHeader>()
                .GroupBy(o => o.Customer!.Name)
                .Select(g => new { Name = g.Key, Total = g.Sum(o => o.Total), Big = g.Count(o => o.Total > 15) })
                .OrderBy(x => x.Name)
                .ToList();

            Assert.Equal(new[] { "Ann", "Cy" }, rows.Select(r => r.Name).ToArray());
            Assert.Equal(30m, rows[0].Total);
            Assert.Equal(1, rows[0].Big);
            Assert.Equal(1, rows[1].Big);
        }

        [Fact]
        public void GroupBy_Groups_AreBuiltInMemoryFromOneQuery()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var log = new StringWriter();
            dc.Log = log;

            var groups = dc.GetTable<Customer>().GroupBy(c => c.Region).ToList();
            var east = groups.Single(g => g.Key == "East");

            Assert.Equal(2, groups.Count);
            Assert.Equal(new[] { "Ann", "Cy" }, east.Select(c => c.Name).OrderBy(n => n).ToArray());
            Assert.Same(dc.Find<Customer>(1), east.Single(c => c.Name == "Ann"));
            Assert.Equal(1, Selects(log));

            var named = dc.GetTable<Customer>()
                .GroupBy(c => c.Region)
                .Select(g => new { g.Key, Names = g.Select(c => c.Name).OrderBy(n => n).ToList() })
                .OrderBy(x => x.Key)
                .ToList();
            Assert.Equal(new[] { "Ann", "Cy" }, named[0].Names);

            Assert.Equal(2, dc.GetTable<Customer>().GroupBy(c => c.Region).AsQueryable().Count());
        }

        [Fact]
        public void LeftJoin_WithDefaultIfEmpty()
        {
            using var db = new Db();
            SeedOrders(db);
            using var dc = db.NewContext();

            var rows = (from c in dc.GetTable<Customer>()
                        join o in dc.GetTable<OrderHeader>() on (int?)c.CustomerId equals o.CustomerId into orders
                        from o in orders.DefaultIfEmpty()
                        orderby c.CustomerId, o.Total
                        select new { c.Name, Total = (decimal?)o.Total }).ToList();

            Assert.Equal(new[] { "Ann", "Ann", "Bob", "Cy" }, rows.Select(r => r.Name).ToArray());
            Assert.Null(rows[2].Total);
            Assert.Equal(30m, rows[3].Total);

            using var cmd = dc.GetCommand(from c in dc.GetTable<Customer>()
                                          join o in dc.GetTable<OrderHeader>() on (int?)c.CustomerId equals o.CustomerId into orders
                                          from o in orders.DefaultIfEmpty()
                                          select new { c.Name, o });
            Assert.Contains("LEFT OUTER JOIN", cmd.CommandText);
        }

        [Fact]
        public void LeftJoin_ReadsAMissingEntityAsNull()
        {
            using var db = new Db();
            SeedOrders(db);
            using var dc = db.NewContext();

            var rows = (from c in dc.GetTable<Customer>()
                        join o in dc.GetTable<OrderHeader>() on (int?)c.CustomerId equals o.CustomerId into orders
                        from o in orders.DefaultIfEmpty()
                        where c.Name == "Bob"
                        select new { c, o }).ToList();

            var row = Assert.Single(rows);
            Assert.Equal("Bob", row.c.Name);
            Assert.Null(row.o);
        }

        [Fact]
        public void GroupJoin_CountAndCollection()
        {
            using var db = new Db();
            SeedOrders(db);
            using var dc = db.NewContext();

            var counts = (from c in dc.GetTable<Customer>()
                          join o in dc.GetTable<OrderHeader>() on (int?)c.CustomerId equals o.CustomerId into orders
                          orderby c.CustomerId
                          select new { c.Name, Count = orders.Count() }).ToList();
            Assert.Equal(new[] { 2, 0, 1 }, counts.Select(x => x.Count).ToArray());

            var lists = (from c in dc.GetTable<Customer>()
                         join o in dc.GetTable<OrderHeader>() on (int?)c.CustomerId equals o.CustomerId into orders
                         orderby c.CustomerId
                         select new { c.Name, Orders = orders }).ToList();
            Assert.Equal(2, lists[0].Orders.Count());
            Assert.Empty(lists[1].Orders);
        }

        [Fact]
        public void SetOperations_OnValues()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            var east = customers.Where(c => c.Region == "East").Select(c => c.Name);
            var rank3 = customers.Where(c => c.Rank == 3).Select(c => c.Name);

            Assert.Equal(new[] { "Ann", "Cy" }, east.Union(rank3).OrderBy(n => n).ToArray());
            Assert.Equal(3, east.Concat(rank3).Count());
            Assert.Equal(new[] { "Cy" }, east.Intersect(rank3).ToArray());
            Assert.Equal(new[] { "Ann" }, east.Except(rank3).ToArray());
        }

        [Fact]
        public void SetOperations_OnEntitiesAndObjects()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            var both = customers.Where(c => c.Region == "West").Union(customers.Where(c => c.Rank == 3)).OrderBy(c => c.Name).ToList();
            Assert.Equal(new[] { "Bob", "Cy" }, both.Select(c => c.Name).ToArray());
            Assert.Same(dc.Find<Customer>(2), both[0]);

            var pairs = customers.Where(c => c.Active).Select(c => new { c.Name, c.Region })
                .Union(customers.Where(c => c.Region == "West").Select(c => new { c.Name, c.Region }))
                .OrderBy(x => x.Name)
                .ToList();
            Assert.Equal(new[] { "Ann", "Bob", "Cy" }, pairs.Select(x => x.Name).ToArray());
            Assert.Equal("West", pairs[1].Region);

            var animals = dc.GetTable<Animal>().Where(a => a.Name == "Tom").Concat(dc.GetTable<Animal>().Where(a => a.Name == "Rex")).ToList();
            Assert.IsType<Cat>(animals.Single(a => a.Name == "Tom"));
            Assert.Equal(9, ((Cat)animals.Single(a => a.Name == "Tom")).Lives);
        }

        [Fact]
        public void Contains_AgainstAnotherQuery()
        {
            using var db = new Db();
            SeedOrders(db);
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();
            var buyers = dc.GetTable<OrderHeader>().Select(o => o.CustomerId);

            Assert.Equal(new[] { "Ann", "Cy" }, customers.Where(c => buyers.Contains(c.CustomerId)).OrderBy(c => c.Name).Select(c => c.Name).ToArray());
            Assert.Equal(new[] { "Bob" }, customers.Where(c => !buyers.Contains(c.CustomerId)).Select(c => c.Name).ToArray());

            Assert.True(customers.Select(c => c.Name).Contains("Bob"));
            Assert.False(customers.Where(c => c.Active).Contains(dc.Find<Customer>(2)!));

            Assert.Equal(new[] { "Blues" }, dc.GetTable<Team>().Where(t => t.Players.Select(p => p.Name).Contains("Old")).Select(t => t.Name).ToArray());
        }

        [Fact]
        public void OfType_Is_And_As()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var animals = dc.GetTable<Animal>();

            var cats = animals.OfType<Cat>().ToList();
            Assert.Equal("Tom", Assert.Single(cats).Name);
            Assert.Equal(1, animals.OfType<Cat>().Count(c => c.Lives > 5));
            Assert.Equal(new[] { "Rex" }, animals.Where(a => a is Dog).Select(a => a.Name).ToArray());
            Assert.Equal(new[] { "Tom" }, animals.Where(a => (a as Cat) != null).Select(a => a.Name).ToArray());
            Assert.Equal(4, animals.Cast<Animal>().Count());
        }

        [Fact]
        public void OperatorsAfterSkipOrTake_RunOverADerivedTable()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal(new[] { "Ann" }, customers.OrderBy(c => c.CustomerId).Take(2).Where(c => c.Active).Select(c => c.Name).ToArray());

            // The ordering before Take carries over.
            Assert.Equal(new[] { "Cy", "Ann" },
                customers.OrderByDescending(c => c.CustomerId).Take(3).Where(c => c.Name != "Bob").Select(c => c.Name).ToArray());

            Assert.Equal(1, customers.OrderBy(c => c.CustomerId).Take(2).Count(c => c.Active));

            var upper = customers.Select(c => c.Region).Distinct().Select(r => r!.ToUpper()).ToList();
            Assert.Equal(new[] { "EAST", "WEST" }, upper.OrderBy(r => r).ToArray());

            var page = customers.OrderBy(c => c.Name).Select(c => new { c.Name, c.Rank }).Take(2).Where(x => x.Rank != null).ToList();
            Assert.Equal("Ann", Assert.Single(page).Name);
        }

        [Fact]
        public void CompiledQuery_RunsWithArguments()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var byRegion = CompiledQuery.Compile((TestContext ctx, string region) => ctx.GetTable<Customer>().Where(c => c.Region == region));
            var count = CompiledQuery.Compile((TestContext ctx) => ctx.GetTable<Customer>().Count());

            Assert.Equal(2, byRegion(dc, "East").Count());
            Assert.Equal("Bob", byRegion(dc, "West").Single().Name);
            Assert.Equal(3, count(dc));
        }

        // ------------------------------------------------------------ EntitySet, DeleteOnNull, lifecycle hooks and overrides

        [Fact]
        public void EntitySet_IsAFullList_WithFixUpForEveryChange()
        {
            var added = new List<string>();
            var removed = new List<string>();
            var set = new EntitySet<Player>(onAdd: p => added.Add(p.Name), onRemove: p => removed.Add(p.Name));

            var a = new Player { Name = "A" };
            var b = new Player { Name = "B" };
            var c = new Player { Name = "C" };

            set.Add(a);
            set.Insert(0, b);
            set.AddRange(new[] { c, a });   // a is already there: nothing happens

            Assert.Equal(new[] { "B", "A", "C" }, set.Select(p => p.Name).ToArray());
            Assert.Equal(1, set.IndexOf(a));
            Assert.True(set.Contains(c));
            Assert.Same(b, set[0]);

            var d = new Player { Name = "D" };
            set[2] = d;                       // replaces C
            set.RemoveAt(0);                  // removes B
            Assert.True(set.Remove(a));
            Assert.False(set.Remove(a));

            Assert.Equal(new[] { "D" }, set.Select(p => p.Name).ToArray());
            Assert.Equal(new[] { "A", "B", "C", "D" }, added.ToArray());
            Assert.Equal(new[] { "C", "B", "A" }, removed.ToArray());

            set.Clear();
            Assert.Empty(set);
            Assert.Equal("D", removed.Last());

            var array = new Player[1];
            set.Add(a);
            set.CopyTo(array, 0);
            Assert.Same(a, array[0]);
        }

        [Fact]
        public void EntitySet_ReportsChanges_ForDataBinding()
        {
            var set = new EntitySet<Player>();
            var collectionChanges = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            var listChanges = new List<System.ComponentModel.ListChangedType>();
            set.CollectionChanged += (_, e) => collectionChanges.Add(e.Action);
            set.ListChanged += (_, e) => listChanges.Add(e.ListChangedType);

            var a = new Player { Name = "A" };
            set.Add(a);
            set[0] = new Player { Name = "B" };
            set.Remove(set[0]);
            set.Add(a);
            set.Clear();

            Assert.Equal(new[]
            {
                System.Collections.Specialized.NotifyCollectionChangedAction.Add,
                System.Collections.Specialized.NotifyCollectionChangedAction.Replace,
                System.Collections.Specialized.NotifyCollectionChangedAction.Remove,
                System.Collections.Specialized.NotifyCollectionChangedAction.Add,
                System.Collections.Specialized.NotifyCollectionChangedAction.Reset,
            }, collectionChanges.ToArray());

            Assert.Equal(new[]
            {
                System.ComponentModel.ListChangedType.ItemAdded,
                System.ComponentModel.ListChangedType.ItemChanged,
                System.ComponentModel.ListChangedType.ItemDeleted,
                System.ComponentModel.ListChangedType.ItemAdded,
                System.ComponentModel.ListChangedType.Reset,
            }, listChanges.ToArray());

            // The non-generic IList data binding uses.
            System.Collections.IList list = set;
            Assert.Equal(0, list.Add(a));
            Assert.True(list.Contains(a));
            Assert.False(list.IsFixedSize);
        }

        [Fact]
        public void EntitySet_LoadsOnDemand_AndCanBeGivenASource()
        {
            int loads = 0;
            var set = new EntitySet<Player>(() => { loads++; return new[] { new Player { Name = "X" } }; });

            Assert.True(set.IsDeferred);
            Assert.False(set.HasLoadedOrAssignedValues);
            Assert.Equal(0, loads);

            set.Load();
            Assert.Equal(1, loads);
            Assert.False(set.IsDeferred);
            Assert.Single(set);
            Assert.Equal(1, loads);

            var sourced = new EntitySet<Player>();
            sourced.SetSource(new[] { new Player { Name = "Y" }, new Player { Name = "Z" } });
            Assert.True(sourced.IsDeferred);
            Assert.Equal(2, sourced.Count);
            Assert.Throws<InvalidOperationException>(() => sourced.SetSource(Array.Empty<Player>()));
        }

        [Fact]
        public void EntitySet_BindingList_StaysInStepBothWays()
        {
            var set = new EntitySet<Player>();
            var a = new Player { Name = "A" };
            set.Add(a);

            var binding = set.GetNewBindingList();
            Assert.Equal(1, binding.Count);

            var b = new Player { Name = "B" };
            binding.Add(b);
            Assert.True(set.Contains(b));

            set.Remove(a);
            Assert.Equal(1, binding.Count);
            Assert.Same(b, binding[0]);

            binding.RemoveAt(0);
            Assert.Empty(set);
        }

        [Fact]
        public void EntitySet_OnALoadedEntity_SavesChangesMadeThroughTheList()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = dc.Find<Team>(1)!;
            var newcomer = new Player { Name = "Newcomer" };
            team.Players.Insert(0, newcomer);     // onAdd sets newcomer.Team, so it is inserted
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal(2, check.Find<Team>(1)!.Players.Count);
            Assert.Equal(1, newcomer.TeamId);
        }

        [Fact]
        public void DeleteOnNull_RemovingAChild_DeletesIt()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var folder = dc.Find<Folder>(1)!;
            var plan = folder.Docs.Single(d => d.Title == "Plan");
            folder.Docs.Remove(plan);

            Assert.Contains(plan, dc.GetChangeSet().Deletes);   // GetChangeSet already shows it as a delete
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal(new[] { "Notes" }, check.GetTable<Doc>().Select(d => d.Title).ToArray());
        }

        [Fact]
        public void DeleteOnNull_MovingAChild_DoesNotDeleteIt()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var inbox = dc.Find<Folder>(1)!;
            var archive = dc.Find<Folder>(2)!;
            var plan = inbox.Docs.Single(d => d.Title == "Plan");

            archive.Docs.Add(plan);
            dc.SubmitChanges();

            using var check = db.NewContext();
            Assert.Equal(2, check.Find<Doc>(plan.DocId)!.FolderId);
            Assert.Equal(2, check.GetTable<Doc>().Count());
        }

        [Fact]
        public void RemovingAChildWithARequiredForeignKey_WithoutDeleteOnNull_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var folder = dc.Find<Folder>(1)!;
            folder.Memos.Remove(folder.Memos.Single());

            var error = Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());
            Assert.Contains("Memo.FolderId", error.Message);

            using var check = db.NewContext();
            Assert.Equal(1, check.GetTable<Memo>().Count());
        }

        [Fact]
        public void LifecycleHooks_OnCreatedOnLoadedOnValidate()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ann = dc.Find<HookedCustomer>(1)!;
            Assert.Equal(1, ann.CreatedCalls);
            Assert.Equal(1, ann.LoadedCalls);

            Assert.Same(ann, dc.GetTable<HookedCustomer>().Single(c => c.CustomerId == 1));
            Assert.Equal(1, ann.LoadedCalls);   // already tracked: not loaded again

            ann.Region = "North";
            var bob = dc.Find<HookedCustomer>(2)!;
            dc.DeleteOnSubmit(bob);
            var dee = new HookedCustomer { Name = "Dee", Active = true };
            dc.InsertOnSubmit(dee);
            dc.SubmitChanges();

            Assert.Equal(new[] { ChangeAction.Update }, ann.Validated.ToArray());
            Assert.Equal(new[] { ChangeAction.Delete }, bob.Validated.ToArray());
            Assert.Equal(new[] { ChangeAction.Insert }, dee.Validated.ToArray());
            Assert.Equal(1, dee.CreatedCalls);

            var nameless = new HookedCustomer { Name = "", Active = true };
            dc.InsertOnSubmit(nameless);
            Assert.Throws<InvalidOperationException>(() => dc.SubmitChanges());

            using var check = db.NewContext();
            Assert.Equal(3, check.GetTable<Customer>().Count());   // Ann, Cy, Dee: the nameless one never went in
        }

        [Fact]
        public void Overrides_ReplaceTheInsertUpdateAndDeleteOfAType()
        {
            using var db = new Db();
            using var dc = new OverridingContext(db.Connection);

            var dee = new Customer { Name = "Dee", Active = true };
            dc.InsertOnSubmit(dee);
            var ann = dc.Find<Customer>(1)!;
            ann.Rank = 5;
            var cy = dc.Find<Customer>(3)!;
            dc.DeleteOnSubmit(cy);
            dc.SubmitChanges();

            Assert.Equal(new[] { "insert Dee", "update Ann", "delete Cy" }, dc.Calls.ToArray());
            Assert.True(dee.CustomerId > 0);   // the default insert read the key back

            using var check = db.NewContext();
            Assert.Equal("Unset", check.Find<Customer>(dee.CustomerId)!.Region);
            Assert.Equal(5, check.Find<Customer>(1)!.Rank);
            Assert.False(check.Find<Customer>(3)!.Active);   // soft-deleted: still there

            Assert.Throws<InvalidOperationException>(() => dc.CallDynamicInsertOutsideSubmit(new Customer { Name = "X" }));
        }

        [Fact]
        public void Load_NullColumn_ReplacesPropertyInitializer()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var p = dc.Find<Profile>(1)!;

            Assert.Null(p.Nickname);   // not the "" the property is initialised with
            Assert.Null(p.Score);      // not the 5 the property is initialised with
        }

        [Fact]
        public void Load_NullColumn_Untracked_ReplacesPropertyInitializer()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            dc.ObjectTrackingEnabled = false;

            var p = dc.Find<Profile>(1)!;

            Assert.Null(p.Nickname);
            Assert.Null(p.Score);
        }

        [Fact]
        public void Load_NonNullColumn_OverInitializer_LoadsValue()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var p = dc.Find<Profile>(2)!;

            Assert.Equal("Zed", p.Nickname);
            Assert.Equal(7, p.Score);
        }

        [Fact]
        public void Update_NullColumnSetToInitializerValue_IsSaved()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            // The column is NULL; setting it to the value the property is
            // initialised with is a real change and has to reach the database.
            var p = dc.Find<Profile>(1)!;
            p.Nickname = "";
            p.Score = 5;
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            var reloaded = dc2.Find<Profile>(1)!;
            Assert.Equal("", reloaded.Nickname);
            Assert.Equal(5, reloaded.Score);
        }

        [Fact]
        public void Load_NullIntoNonNullableValueType_Throws()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            // Customer 2 has a NULL Rank; StrictCustomer declares Rank as int.
            var ex = Assert.Throws<InvalidOperationException>(() => dc.Find<StrictCustomer>(2));

            Assert.Contains("Rank", ex.Message);
        }

        [Fact]
        public void Load_NonNullableValueType_WithValue_StillLoads()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Equal(3, dc.Find<StrictCustomer>(3)!.Rank);
        }

        // ---- API surface: GetTable(Type), Translate, Mapping, change inspection, databases, [Function] ----

        [Fact]
        public void GetTableOfType_QueriesAndRegistersChanges()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var table = dc.GetTable(typeof(Customer));

            Assert.Same(dc, table.Context);
            Assert.Equal(typeof(Customer), table.ElementType);
            Assert.False(table.IsReadOnly);

            var active = ((IQueryable<Customer>)table).Where(c => c.Active).OrderBy(c => c.Name).Select(c => c.Name).ToList();
            Assert.Equal(new[] { "Ann", "Cy" }, active);

            var added = new Customer { Name = "Dee", Active = true };
            table.InsertOnSubmit(added);
            dc.SubmitChanges();

            Assert.NotEqual(0, added.CustomerId);
            Assert.Equal(4, dc.GetTable<Customer>().Count());

            Assert.Throws<ArgumentException>(() => table.InsertOnSubmit(new OrderHeader()));
            Assert.Throws<ArgumentException>(() => dc.GetTable(typeof(string)));
        }

        [Fact]
        public void GetTable_IsReadOnly_WhenTrackingIsOff()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            dc.ObjectTrackingEnabled = false;

            Assert.True(dc.GetTable<Customer>().IsReadOnly);

            // An EntityTable is also LINQ to SQL's ITable<T>.
            ITable<Customer> typed = dc.GetTable<Customer>();
            Assert.Equal(3, typed.Count());
        }

        [Fact]
        public void GetModifiedMembers_ListsChangedColumnsWithOriginalValues()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var table = dc.GetTable<Customer>();

            var ann = dc.Find<Customer>(1)!;
            Assert.Empty(table.GetModifiedMembers(ann));

            ann.Name = "Anne";
            ann.Rank = 5;

            var changed = table.GetModifiedMembers(ann).OrderBy(m => m.Member.Name).ToList();
            Assert.Equal(new[] { "Name", "Rank" }, changed.Select(m => m.Member.Name).ToArray());
            Assert.Equal("Ann", changed[0].OriginalValue);
            Assert.Equal("Anne", changed[0].CurrentValue);
            Assert.Equal(1, Convert.ToInt32(changed[1].OriginalValue));
            Assert.Equal(5, Convert.ToInt32(changed[1].CurrentValue));

            dc.SubmitChanges();
            Assert.Empty(table.GetModifiedMembers(ann));

            // Not tracked, or waiting to be inserted: nothing to report.
            var stranger = new Customer { Name = "New" };
            Assert.Empty(table.GetModifiedMembers(stranger));
            table.InsertOnSubmit(stranger);
            stranger.Name = "Newer";
            Assert.Empty(table.GetModifiedMembers(stranger));
        }

        [Fact]
        public void GetOriginalEntityState_ReturnsUntrackedCopyOfLoadedValues()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var table = dc.GetTable<Customer>();

            var ann = dc.Find<Customer>(1)!;
            ann.Name = "Anne";
            ann.Region = null;

            var original = table.GetOriginalEntityState(ann)!;
            Assert.NotSame(ann, original);
            Assert.Equal(1, original.CustomerId);
            Assert.Equal("Ann", original.Name);
            Assert.Equal("East", original.Region);
            Assert.Equal(1, original.Rank);

            // The copy is not tracked: saving changes only the real entity's row.
            dc.SubmitChanges();
            Assert.Empty(dc.GetChangeSet().Inserts);
            Assert.Equal("Anne", table.GetOriginalEntityState(ann)!.Name);

            Assert.Null(table.GetOriginalEntityState(new Customer { Name = "Stranger" }));

            var pending = new Customer { Name = "Pending" };
            table.InsertOnSubmit(pending);
            Assert.Equal("Pending", table.GetOriginalEntityState(pending)!.Name);
        }

        [Fact]
        public void ExecuteQueryOfType_ReturnsEntitiesOrScalars()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var east = dc.ExecuteQuery(typeof(Customer), "SELECT * FROM Customer WHERE Region = {0} ORDER BY CustomerId", "East")
                         .Cast<Customer>()
                         .ToList();

            Assert.Equal(new[] { "Ann", "Cy" }, east.Select(c => c.Name).ToArray());
            Assert.Same(east[0], dc.Find<Customer>(1));

            var names = dc.ExecuteQuery(typeof(string), "SELECT Name FROM Customer ORDER BY Name").Cast<string>().ToList();
            Assert.Equal(new[] { "Ann", "Bob", "Cy" }, names);
        }

        [Fact]
        public void Translate_ReadsAReaderYouExecuted()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            using (var cmd = db.Connection.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM Customer ORDER BY CustomerId";
                using var reader = cmd.ExecuteReader();

                var customers = dc.Translate<Customer>(reader).ToList();
                Assert.Equal(3, customers.Count);
                Assert.Same(customers[0], dc.Find<Customer>(1));
            }

            using (var cmd = db.Connection.CreateCommand())
            {
                cmd.CommandText = "SELECT Region AS Name, COUNT(*) AS Rank FROM Customer GROUP BY Region ORDER BY Region";
                using var reader = cmd.ExecuteReader();

                var summaries = dc.Translate(typeof(CustomerSummary), reader).Cast<CustomerSummary>().ToList();
                Assert.Equal(new[] { "East", "West" }, summaries.Select(s => s.Name).ToArray());
                Assert.Equal(new int?[] { 2, 1 }, summaries.Select(s => s.Rank).ToArray());
            }
        }

        [Fact]
        public void Translate_MultipleResultSets_ReadsEachInOrder()
        {
            using var dc = new TestContext(new ScriptedConnection());

            var names = new System.Data.DataTable();
            names.Columns.Add("Name", typeof(string));
            names.Rows.Add("Ann");
            names.Rows.Add("Bob");
            names.Rows.Add("Cy");

            using var reader = new System.Data.DataTableReader(new[] { CustomerRows((1, "Ann")), names });

            using var results = dc.Translate(reader);

            Assert.Equal("Ann", results.GetResult<Customer>().Single().Name);
            Assert.Equal(new[] { "Ann", "Bob", "Cy" }, results.GetResult<string>().ToArray());
            Assert.Null(results.ReturnValue);
        }

        [Fact]
        public void Mapping_DescribesTablesTypesAndAssociations()
        {
            using var dc = new MappedContext(new ScriptedConnection());
            var model = dc.Mapping;

            Assert.Same(model, dc.Mapping);
            Assert.Equal(typeof(MappedContext), model.ContextType);

            // The declared tables, and those their associations lead to.
            var tables = model.GetTables().Select(t => t.RowType.Type).ToList();
            foreach (var type in new[] { typeof(OrderHeader), typeof(Customer), typeof(Folder), typeof(Doc), typeof(Memo), typeof(Animal), typeof(Bin), typeof(Shelf), typeof(Widget) })
                Assert.Contains(type, tables);

            // Inheritance: every class is stored in the root's table.
            var cat = model.GetMetaType(typeof(Cat))!;
            var animal = model.GetMetaType(typeof(Animal))!;
            Assert.Same(animal, cat.InheritanceRoot);
            Assert.Same(animal, cat.InheritanceBase);
            Assert.Equal("C", cat.InheritanceCode);
            Assert.True(animal.IsInheritanceDefault);
            Assert.Equal("Kind", animal.Discriminator!.Name);
            Assert.Equal("[Animal]", model.GetTable(typeof(Cat))!.TableName);
            Assert.Contains(cat, animal.DerivedTypes);

            // Columns.
            var customer = model.GetMetaType(typeof(Customer))!;
            var key = Assert.Single(customer.IdentityMembers);
            Assert.Equal("CustomerId", key.Name);
            Assert.True(key.IsPrimaryKey);
            Assert.True(key.IsDbGenerated);
            Assert.Same(key, customer.DBGeneratedIdentityMember);
            Assert.False(customer.GetDataMember(typeof(Customer).GetProperty("Active")!)!.CanBeNull);
            Assert.True(customer.GetDataMember(typeof(Customer).GetProperty("Rank")!)!.CanBeNull);
            Assert.Equal("Version", model.GetMetaType(typeof(Widget))!.VersionMember!.Name);

            // A composite foreign key with no collection on the other side.
            var bin = Assert.Single(model.GetMetaType(typeof(Bin))!.Associations);
            Assert.True(bin.IsForeignKey);
            Assert.Equal(typeof(Shelf), bin.OtherType.Type);
            Assert.Equal(new[] { "ShelfAisle", "ShelfBay" }, bin.ThisKey.Select(m => m.Name).ToArray());
            Assert.Equal(new[] { "Aisle", "Bay" }, bin.OtherKey.Select(m => m.Name).ToArray());
            Assert.Null(bin.OtherMember);
            Assert.True(bin.IsNullable);

            // Both sides of a one-to-many relationship.
            var docs = model.GetMetaType(typeof(Folder))!.Associations.Single(a => a.ThisMember.Name == "Docs");
            Assert.True(docs.IsMany);
            Assert.Equal(typeof(Doc), docs.OtherType.Type);
            Assert.Equal("Folder", docs.OtherMember!.Name);
            Assert.Equal("FolderId", Assert.Single(docs.OtherKey).Name);

            var folder = Assert.Single(model.GetMetaType(typeof(Doc))!.Associations);
            Assert.True(folder.DeleteOnNull);
            Assert.False(folder.IsNullable);
            Assert.Equal("Docs", folder.OtherMember!.Name);
            Assert.Same(folder, folder.ThisMember.Association);
        }

        [Fact]
        public void Mapping_DescribesFunctions()
        {
            using var dc = new FunctionContext(new ScriptedConnection());
            var model = dc.Mapping;

            var names = model.GetFunctions().Select(f => f.Name).ToList();
            Assert.Contains("GetCustomers", names);
            Assert.Contains("Twice", names);
            Assert.DoesNotContain("NotAFunction", names);
            Assert.Null(model.GetFunction(typeof(FunctionContext).GetMethod(nameof(FunctionContext.NotAFunction))!));

            var procedure = model.GetFunction(typeof(FunctionContext).GetMethod(nameof(FunctionContext.GetCustomers))!)!;
            Assert.Equal("dbo.GetCustomers", procedure.MappedName);
            Assert.False(procedure.IsComposable);
            Assert.Equal("Region", procedure.Parameters[0].MappedName);
            Assert.Equal("NVarChar(20)", procedure.Parameters[0].DbType);
            Assert.True(procedure.Parameters[1].IsOutput);
            Assert.Equal(typeof(int?), procedure.Parameters[1].ParameterType);
            Assert.Equal(new[] { typeof(Customer) }, procedure.ResultRowTypes.ToArray());

            var report = model.GetFunction(typeof(FunctionContext).GetMethod(nameof(FunctionContext.Report))!)!;
            Assert.True(report.HasMultipleResults);
            Assert.Equal(new[] { typeof(Customer), typeof(CustomerSummary) }, report.ResultRowTypes.ToArray());
        }

        [Fact]
        public void GetCreateDatabaseScript_CreatesTablesKeysAndForeignKeys()
        {
            using var dc = new MappedContext(new ScriptedConnection());
            var script = dc.GetCreateDatabaseScript();

            string Table(string name) => script.Single(s => s.StartsWith("CREATE TABLE [" + name + "] (", StringComparison.Ordinal));

            var customer = Table("Customer");
            Assert.Contains("[CustomerId] INT IDENTITY(1,1) NOT NULL", customer);
            Assert.Contains("[Name] NVARCHAR(MAX) NULL", customer);
            Assert.Contains("[Active] BIT NOT NULL", customer);
            Assert.Contains("[Rank] INT NULL", customer);
            Assert.Contains("CONSTRAINT [PK_Customer] PRIMARY KEY ([CustomerId])", customer);

            var order = Table("OrderHeader");
            Assert.Contains("[Total] DECIMAL(29, 4) NOT NULL", order);

            // One table for the hierarchy; a derived class's columns allow NULL.
            var animal = Table("Animal");
            Assert.Contains("[Kind] NVARCHAR(MAX) NOT NULL", animal);
            Assert.Contains("[Lives] INT NULL", animal);
            Assert.Contains("[CanFetch] BIT NULL", animal);
            Assert.DoesNotContain(script, s => s.StartsWith("CREATE TABLE [Cat]", StringComparison.Ordinal));

            // A composite key is not an identity.
            var shelf = Table("Shelf");
            Assert.Contains("[Aisle] INT NOT NULL", shelf);
            Assert.Contains("PRIMARY KEY ([Aisle], [Bay])", shelf);

            Assert.Contains("ALTER TABLE [Bin] ADD CONSTRAINT [FK_Bin_Shelf] FOREIGN KEY ([ShelfAisle], [ShelfBay]) REFERENCES [Shelf] ([Aisle], [Bay])", script);
            Assert.Contains("ALTER TABLE [Doc] ADD CONSTRAINT [FK_Doc_Folder] FOREIGN KEY ([FolderId]) REFERENCES [Folder] ([FolderId])", script);
            Assert.Contains("ALTER TABLE [OrderHeader] ADD CONSTRAINT [FK_OrderHeader_Customer] FOREIGN KEY ([CustomerId]) REFERENCES [Customer] ([CustomerId])", script);

            // Every table exists before the first foreign key refers to it.
            int lastCreate = script.ToList().FindLastIndex(s => s.StartsWith("CREATE TABLE", StringComparison.Ordinal));
            int firstForeignKey = script.ToList().FindIndex(s => s.StartsWith("ALTER TABLE", StringComparison.Ordinal));
            Assert.True(lastCreate < firstForeignKey);
        }

        [Fact]
        public void CreateDatabase_CreatesTheDatabaseOnTheServer_ThenTheTables()
        {
            var conn = new ScriptedConnection();
            var server = new ScriptedConnection();
            using var dc = new MappedContext(conn) { ServerConnection = () => server };

            dc.CreateDatabase();

            Assert.Equal("CREATE DATABASE [scripted]", Assert.Single(server.Commands).CommandText);
            Assert.Equal(dc.GetCreateDatabaseScript().ToArray(), conn.Commands.Select(c => c.CommandText).ToArray());
        }

        [Fact]
        public void DatabaseExists_AndDeleteDatabase_RunOnTheServer()
        {
            var server = new ScriptedConnection();
            var found = new System.Data.DataTable();
            found.Columns.Add("Exists", typeof(int));
            found.Rows.Add(1);
            server.ResultSets.Add(found);

            using var dc = new MappedContext(new ScriptedConnection()) { ServerConnection = () => server };

            Assert.True(dc.DatabaseExists());
            var check = Assert.Single(server.Commands);
            Assert.Contains("DB_ID(@name)", check.CommandText);
            Assert.Equal("scripted", check.SentValues["@name"]);

            server.Commands.Clear();
            dc.DeleteDatabase();
            Assert.Equal("DROP DATABASE [scripted]", Assert.Single(server.Commands).CommandText);
        }

        [Fact]
        public void DatabaseMethods_NeedASqlServerConnection()
        {
            using var dc = new TestContext(new ScriptedConnection());

            Assert.Throws<NotSupportedException>(() => dc.DatabaseExists());
        }

        [Fact]
        public void CreateServerConnection_PointsTheConnectionStringAtMaster()
        {
            using var dc = new SqlServerContext("Data Source=server;Initial Catalog=Shop;Integrated Security=True");
            using var server = dc.Server();

            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(server.ConnectionString);
            Assert.Equal("master", builder.InitialCatalog);
            Assert.Equal("server", builder.DataSource);
            Assert.False(builder.Pooling);
            Assert.False(builder.Enlist);
        }

        [Fact]
        public void FunctionMethod_StoredProcedure_ReturnsRowsAndRefParameter()
        {
            var conn = new ScriptedConnection { ReturnValue = 7 };
            conn.ResultSets.Add(CustomerRows((1, "Ann"), (3, "Cy")));
            conn.OutputValues["@count"] = 2;

            using var dc = new FunctionContext(conn);

            int? count = 5;
            var rows = dc.GetCustomers("East", ref count);

            Assert.Equal(new[] { "Ann", "Cy" }, rows.Select(c => c.Name).ToArray());
            Assert.Equal(7, Convert.ToInt32(rows.ReturnValue));
            Assert.Equal(2, count);

            var cmd = Assert.Single(conn.Commands);
            Assert.Equal(System.Data.CommandType.StoredProcedure, cmd.CommandType);
            Assert.Equal("dbo.GetCustomers", cmd.CommandText);
            Assert.Equal("East", cmd.SentValues["@Region"]);
            Assert.Equal(System.Data.DbType.String, cmd.Parameters["@Region"].DbType);
            Assert.Equal(20, cmd.Parameters["@Region"].Size);
            Assert.Equal(System.Data.ParameterDirection.InputOutput, cmd.Parameters["@count"].Direction);
            Assert.Equal(5, cmd.SentValues["@count"]);

            // The rows are tracked like any other query's.
            Assert.Same(rows.First(), dc.Find<Customer>(1));
        }

        [Fact]
        public void FunctionMethod_StoredProcedure_ReturnsReturnValueAndOutParameter()
        {
            var conn = new ScriptedConnection { ReturnValue = 4 };
            conn.OutputValues["@message"] = "done";

            using var dc = new FunctionContext(conn);

            int archived = dc.Archive(30, out var message);

            Assert.Equal(4, archived);
            Assert.Equal("done", message);

            var cmd = Assert.Single(conn.Commands);
            Assert.Equal(30, cmd.SentValues["@days"]);
            Assert.Equal(System.Data.ParameterDirection.Output, cmd.Parameters["@message"].Direction);
            Assert.Equal(-1, cmd.Parameters["@message"].Size);
        }

        [Fact]
        public void FunctionMethod_MultipleResults_ReadsEachResultSet()
        {
            var conn = new ScriptedConnection { ReturnValue = 1 };
            conn.ResultSets.Add(CustomerRows((1, "Ann")));

            var summaries = new System.Data.DataTable();
            summaries.Columns.Add("Name", typeof(string));
            summaries.Columns.Add("Rank", typeof(int));
            summaries.Rows.Add("East", 2);
            conn.ResultSets.Add(summaries);

            using var dc = new FunctionContext(conn);
            using var results = dc.Report("East");

            Assert.Equal("Ann", results.GetResult<Customer>().Single().Name);
            Assert.Equal(2, results.GetResult<CustomerSummary>().Single().Rank);
            Assert.Equal(1, Convert.ToInt32(results.ReturnValue));
        }

        [Fact]
        public void FunctionMethod_ScalarFunction_RunsAloneAndInsideQueries()
        {
            using var db = new Db();
            db.Connection.CreateFunction("Twice", (long value) => value * 2);
            using var dc = new FunctionContext(db.Connection);

            Assert.Equal(42L, dc.Twice(21));

            // Inside a query the function is called in SQL.
            var query = dc.Customers.Where(c => dc.Twice(c.CustomerId) == 6).Select(c => c.Name);
            using (var cmd = dc.GetCommand(query))
                Assert.Contains("Twice([t0].[CustomerId])", cmd.CommandText);
            Assert.Equal("Cy", query.Single());

            var doubled = dc.Customers.OrderBy(c => c.CustomerId).Select(c => new { c.Name, Doubled = dc.Twice(c.CustomerId) }).ToList();
            Assert.Equal(new long?[] { 2, 4, 6 }, doubled.Select(x => x.Doubled).ToArray());
        }

        [Fact]
        public void FunctionMethod_TableValuedFunction_ComposesIntoTheQuery()
        {
            var conn = new ScriptedConnection();
            using var dc = new FunctionContext(conn);

            var query = dc.CustomersIn("East").Where(c => c.Active).OrderBy(c => c.Name);

            using var cmd = dc.GetCommand(query);
            Assert.Contains("FROM dbo.CustomersIn(@p", cmd.CommandText);
            Assert.Contains("[t0].[Active] = 1", cmd.CommandText);
            Assert.Contains(cmd.Parameters.Cast<System.Data.IDataParameter>(), p => Equals(p.Value, "East"));
        }

        [Fact]
        public void FunctionMethod_TableValuedFunctionOfPlainRows_ReadsTheFunction()
        {
            var conn = new ScriptedConnection();
            var rows = new System.Data.DataTable();
            rows.Columns.Add("Name", typeof(string));
            rows.Columns.Add("Rank", typeof(int));
            rows.Rows.Add("East", 2);
            rows.Rows.Add("West", 1);
            conn.ResultSets.Add(rows);

            using var dc = new FunctionContext(conn);

            var top = dc.Summaries(5).Where(s => s.Rank > 1).ToList();

            Assert.Equal("East", Assert.Single(top).Name);
            var cmd = Assert.Single(conn.Commands);
            Assert.Equal("SELECT * FROM dbo.Summaries(@p0)", cmd.CommandText);
            Assert.Equal(5, cmd.SentValues["@p0"]);
        }

        [Fact]
        public void FunctionMethod_Misuse_Throws()
        {
            using var dc = new FunctionContext(new ScriptedConnection());

            var notAFunction = typeof(FunctionContext).GetMethod(nameof(FunctionContext.NotAFunction))!;
            var report = typeof(FunctionContext).GetMethod(nameof(FunctionContext.Report))!;
            var customersIn = typeof(FunctionContext).GetMethod(nameof(FunctionContext.CustomersIn))!;

            Assert.Throws<InvalidOperationException>(() => dc.ExecuteMethodCall(dc, notAFunction));
            Assert.Throws<ArgumentException>(() => dc.ExecuteMethodCall(dc, report));
            Assert.Throws<InvalidOperationException>(() => dc.ExecuteMethodCall(dc, customersIn, "East"));
            Assert.Throws<InvalidOperationException>(() => dc.CreateMethodCallQuery<Customer>(dc, report, "East"));
        }

        // ---- LINQ to SQL parity: navigation wiring, relationships, storage, binding, functions ----

        [Fact]
        public void Navigation_LoadsThroughTheContext_WhenTheEntityDeclaresNoLoader()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var team = dc.Find<Team>(1)!;
            var player = Assert.Single(team.Players);
            Assert.Equal("Old", player.Name);

            // The player's reference back finds the tracked team without a query.
            var log = new StringWriter();
            dc.Log = log;
            Assert.Same(team, player.Team);
            Assert.Equal("", log.ToString());

            // A reference whose field has a loader of its own keeps it.
            var doc = dc.GetTable<Doc>().First(d => d.Title == "Plan");
            Assert.Equal("Inbox", doc.Folder!.Name);

            var memo = dc.GetTable<Memo>().Single();
            Assert.Same(doc.Folder, memo.Folder);
        }

        [Fact]
        public void Navigation_FollowsAssociateWith_AndDeferredLoadingEnabled()
        {
            using var db = new Db();
            using (var seed = db.NewContext())
                seed.ExecuteCommand("INSERT INTO Player (TeamId, Name) VALUES (1, 'Zed'), (1, 'Amy')");

            using (var dc = db.NewContext())
            {
                var options = new DataLoadOptions();
                options.AssociateWith<Team>(t => t.Players.Where(p => p.Name != "Old").OrderBy(p => p.Name));
                dc.LoadOptions = options;

                // No LoadWith: the collection loads on first use, filtered and ordered.
                var team = dc.Find<Team>(1)!;
                Assert.False(team.Players.HasLoadedOrAssignedValues);
                Assert.Equal(new[] { "Amy", "Zed" }, team.Players.Select(p => p.Name).ToArray());
            }

            using (var dc = db.NewContext())
            {
                dc.DeferredLoadingEnabled = false;

                var player = dc.Find<Player>(1)!;
                Assert.Null(player.Team);
                Assert.Empty(dc.Find<Team>(1)!.Players);
            }
        }

        [Fact]
        public void EntityRef_IsAStruct_WithLinqToSqlsConstructors()
        {
            var empty = default(EntityRef<Team>);
            Assert.False(empty.HasLoadedOrAssignedValue);
            Assert.Null(empty.Entity);
            Assert.False(empty.HasLoadedOrAssignedValue);    // nothing to load: still not loaded

            var team = new Team { Name = "Reds" };
            var sourced = new EntityRef<Team>(new[] { team });
            Assert.False(sourced.HasLoadedOrAssignedValue);
            Assert.Same(team, sourced.Entity);
            Assert.True(sourced.HasLoadedOrAssignedValue);

            var copy = new EntityRef<Team>(sourced);
            Assert.Same(team, copy.Entity);

            var assigned = new EntityRef<Team>(team);
            Assert.True(assigned.HasLoadedOrAssignedValue);
            assigned.Entity = null;
            Assert.Null(assigned.Entity);
        }

        [Fact]
        public void Collection_WithoutANavigationBack_LoadsQueriesAndSaves()
        {
            using var db = new Db();
            using var dc = new RelationshipContext(db.Connection);

            var north = dc.Shops.Single(s => s.Code == "N1");
            Assert.Equal(new[] { "Desk", "Lamp" }, north.Items.Select(i => i.Name).OrderBy(n => n).ToArray());

            var withRug = dc.Shops.Where(s => s.Items.Any(i => i.Name == "Rug")).Select(s => s.Name).ToList();
            Assert.Equal(new[] { "South" }, withRug);

            // A new parent and a new child: the parent is inserted first and its key copied into the child.
            var east = new Shop { Code = "E1", Name = "East" };
            var chair = new Item { Name = "Chair", Status = ItemStatus.Draft };
            east.Items.Add(chair);
            dc.Shops.InsertOnSubmit(east);

            // A loaded child moved to a loaded parent's collection takes that parent's key.
            var south = dc.Shops.Single(s => s.Code == "S1");
            var desk = north.Items.Single(i => i.Name == "Desk");
            north.Items.Remove(desk);
            south.Items.Add(desk);

            dc.SubmitChanges();

            Assert.True(east.ShopId > 2);
            Assert.Equal(east.ShopId, chair.ShopId);
            Assert.Equal(south.ShopId, desk.ShopId);

            using var dc2 = new RelationshipContext(db.Connection);
            var options = new DataLoadOptions();
            options.LoadWith<Shop>(s => s.Items);
            dc2.LoadOptions = options;

            var reloaded = dc2.Shops.Single(s => s.Code == "E1");
            Assert.True(reloaded.Items.HasLoadedOrAssignedValues);
            Assert.Equal("Chair", Assert.Single(reloaded.Items).Name);
            Assert.Equal(2, dc2.Shops.Single(s => s.Code == "S1").Items.Count);
        }

        [Fact]
        public void OneToOne_LoadsQueriesAndSaves()
        {
            using var db = new Db();
            using var dc = new RelationshipContext(db.Connection);

            var ada = dc.People.Single(p => p.Name == "Ada");
            Assert.Equal("P-100", ada.Passport!.Number);
            Assert.Same(ada, ada.Passport.Holder);

            var ben = dc.People.Single(p => p.Name == "Ben");
            Assert.Null(ben.Passport);

            Assert.Equal(new[] { "Ada" }, dc.People.Where(p => p.Passport != null).Select(p => p.Name).ToArray());
            Assert.Equal(new[] { "Ada" }, dc.People.Where(p => p.Passport!.Number == "P-100").Select(p => p.Name).ToArray());

            // A new passport reached through the parent's side is inserted, with its foreign key.
            var passport = new Passport { Number = "P-200", Holder = ben };
            ben.Passport = passport;
            dc.SubmitChanges();

            Assert.True(passport.PassportId > 1);

            using var dc2 = new RelationshipContext(db.Connection);
            var options = new DataLoadOptions();
            options.LoadWith<Person>(p => p.Passport);
            dc2.LoadOptions = options;

            var people = dc2.People.OrderBy(p => p.Name).ToList();
            Assert.Equal(new[] { "P-100", "P-200" }, people.Select(p => p.Passport!.Number).ToArray());

            var association = dc2.Mapping.GetMetaType(typeof(Person))!.Associations.Single();
            Assert.True(association.IsUnique);
            Assert.False(association.IsForeignKey);
            Assert.Equal("Holder", association.OtherMember!.Name);
        }

        [Fact]
        public void ForeignKey_ToANonKeyColumn_LoadsQueriesSavesAndCreates()
        {
            using var db = new Db();
            using var dc = new RelationshipContext(db.Connection);

            var lamp = dc.Items.Single(i => i.Name == "Lamp");
            Assert.Equal("South", lamp.CodedShop!.Name);

            Assert.Equal(new[] { "Rug" }, dc.Items.Where(i => i.CodedShop!.Name == "North").Select(i => i.Name).ToArray());

            var west = new Shop { Code = "W1", Name = "West" };
            var stool = new Item { Name = "Stool", CodedShop = west };
            dc.Items.InsertOnSubmit(stool);
            dc.SubmitChanges();

            using (var dc2 = new RelationshipContext(db.Connection))
                Assert.Equal("West", dc2.Items.Single(i => i.Name == "Stool").CodedShop!.Name);

            var association = dc.Mapping.GetMetaType(typeof(Item))!.Associations.Single(a => a.ThisMember.Name == "CodedShop");
            Assert.False(association.IsPrimaryKeyReference);
            Assert.Equal("Code", Assert.Single(association.OtherKey).Name);

            var script = new RelationshipContext(new ScriptedConnection()).GetCreateDatabaseScript();
            Assert.Contains("ALTER TABLE [Shop] ADD CONSTRAINT [UQ_Shop_Code] UNIQUE ([Code])", script);
            Assert.Contains("ALTER TABLE [Item] ADD CONSTRAINT [FK_Item_CodedShop] FOREIGN KEY ([ShopCode]) REFERENCES [Shop] ([Code])", script);
            Assert.True(script.ToList().IndexOf("ALTER TABLE [Shop] ADD CONSTRAINT [UQ_Shop_Code] UNIQUE ([Code])") <
                        script.ToList().IndexOf("ALTER TABLE [Item] ADD CONSTRAINT [FK_Item_CodedShop] FOREIGN KEY ([ShopCode]) REFERENCES [Shop] ([Code])"));
        }

        [Fact]
        public void Columns_AreWrittenThroughTheirFields_SoSetterGuardsDoNotRun()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var player = dc.Find<GuardedPlayer>(1)!;
            Assert.Equal("Old", player.Name);
            Assert.Equal(1, player.TeamId);
            Assert.Equal(0, player.SetterCalls);

            // The generated pattern: once the reference holds a value, the foreign key cannot be set directly.
            var team = new Team { Name = "Blues II" };
            player.Team = team;
            Assert.Throws<ForeignKeyReferenceAlreadyHasValueException>(() => player.TeamId = 5);

            // Saving copies the new team's key into the field, not through the guarded setter.
            dc.InsertOnSubmit(team);
            dc.SubmitChanges();
            Assert.Equal(team.TeamId, player.TeamId);

            using var dc2 = db.NewContext();
            Assert.Equal(team.TeamId, dc2.Find<Player>(1)!.TeamId);
        }

        [Fact]
        public void ReadOnlyProperty_MarkedColumnAndStorage_IsAColumn()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ann = dc.Find<ReadOnlyNameCustomer>(1)!;
            Assert.Equal("Ann", ann.Name);

            ann.Region = "North";
            dc.SubmitChanges();

            using var dc2 = db.NewContext();
            var reloaded = dc2.Find<ReadOnlyNameCustomer>(1)!;
            Assert.Equal("Ann", reloaded.Name);
            Assert.Equal("North", reloaded.Region);
            Assert.Contains("Name", dc2.Mapping.GetMetaType(typeof(ReadOnlyNameCustomer))!.DataMembers.Select(m => m.Name));
        }

        [Fact]
        public void SubmitChanges_AndDispose_CanBeOverridden()
        {
            using var db = new Db();
            AuditingContext dc;
            using (dc = new AuditingContext(db.Connection))
            {
                var ann = dc.Find<Customer>(1)!;
                ann.Name = "Anne";
                dc.SubmitChanges();

                Assert.Equal(1, dc.Saves);
            }

            Assert.True(dc.DisposedWith);

            using var dc2 = db.NewContext();
            Assert.Equal("Audited", dc2.Find<Customer>(1)!.Region);
        }

        [Fact]
        public void Table_BindingList_RegistersInsertsAndDeletes()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var table = dc.GetTable<Customer>();

            var list = table.GetNewBindingList();
            Assert.Equal(3, list.Count);
            Assert.True(list.AllowNew);

            // AddNew, then cancelled: nothing registered.
            list.AddNew();
            ((System.ComponentModel.ICancelAddNew)list).CancelNew(list.Count - 1);
            Assert.Equal(3, list.Count);

            // AddNew, then committed: registered for insertion.
            var added = (Customer)list.AddNew()!;
            added.Name = "Dee";
            ((System.ComponentModel.ICancelAddNew)list).EndNew(list.Count - 1);

            // Removing a loaded row registers its deletion.
            var bob = (Customer)list[1]!;
            list.Remove(bob);

            var changes = dc.GetChangeSet();
            Assert.Same(added, Assert.Single(changes.Inserts));
            Assert.Same(bob, Assert.Single(changes.Deletes));

            // Binding the table itself gives one list, reused.
            var source = (System.ComponentModel.IListSource)table;
            Assert.False(source.ContainsListCollection);
            Assert.Same(source.GetList(), source.GetList());

            // Data binding can sort it.
            var sortable = (System.ComponentModel.IBindingList)source.GetList();
            Assert.True(sortable.SupportsSorting);
            sortable.ApplySort(System.ComponentModel.TypeDescriptor.GetProperties(typeof(Customer))["Name"]!, System.ComponentModel.ListSortDirection.Descending);
            Assert.Equal("Cy", ((Customer)sortable[0]!).Name);
        }

        [Fact]
        public void Query_BindingList_ShowsTheResults()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var query = dc.GetTable<Customer>().Where(c => c.Active);
            var list = ((System.ComponentModel.IListSource)query).GetList();

            Assert.Equal(2, list.Count);

            list.Add(new Customer { Name = "Eve", Active = true });
            Assert.Single(dc.GetChangeSet().Inserts);

            var names = ((System.ComponentModel.IListSource)dc.GetTable<Customer>().Select(c => c.Name)).GetList();
            Assert.Equal(3, names.Count);
        }

        [Fact]
        public void ServerClock_DateParts_AndDateDifferences_AreTranslated()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var meetings = dc.GetTable<Meeting>();

            var past = meetings.Where(m => m.StartsOn < DateTime.Now);
            using (var cmd = dc.GetCommand(past))
                Assert.Contains("datetime('now', 'localtime')", cmd.CommandText);
            Assert.Equal(2, past.Count());
            Assert.Equal(2, meetings.Count(m => m.StartsOn < DateTime.Today.AddDays(1)));

            Assert.Equal("Launch", meetings.Single(m => m.StartsOn.DayOfWeek == DayOfWeek.Sunday).Name);

            var cutoff = new DateTime(2026, 7, 1);
            Assert.Equal("Launch", meetings.Single(m => (cutoff - m.StartsOn).Days > 100).Name);
            Assert.Equal("Launch", meetings.Single(m => (cutoff - m.StartsOn).TotalDays > 100.5).Name);
            Assert.Equal("Launch", meetings.Single(m => SqlMethods.DateDiffDay(m.StartsOn, cutoff) == 108).Name);

            // Outside a query the DateDiff methods count the way SQL Server does.
            Assert.Equal(1, SqlMethods.DateDiffDay(new DateTime(2026, 1, 1, 23, 0, 0), new DateTime(2026, 1, 2, 1, 0, 0)));
            Assert.Equal(13, SqlMethods.DateDiffMonth(new DateTime(2025, 12, 31), new DateTime(2027, 1, 1)));
            Assert.Null(SqlMethods.DateDiffHour((DateTime?)null, DateTime.Now));
        }

        [Fact]
        public void StringMathAndConvertFunctions_AreTranslated()
        {
            using var db = new Db();
            using var dc = db.NewContext();
            var customers = dc.GetTable<Customer>();

            Assert.Equal("Bob", customers.Single(c => c.CustomerId.ToString() == "2").Name);
            Assert.Equal("Cy", customers.Single(c => Convert.ToString(c.CustomerId) == "3").Name);

            string Sql(IQueryable query)
            {
                using var cmd = dc.GetCommand(query);
                return cmd.CommandText;
            }

            Assert.Contains("CHARINDEX(REVERSE(", Sql(customers.Where(c => c.Name.LastIndexOf("n") > 0)));
            Assert.Contains("CHARINDEX(@p0, [t0].[Name], (@p1) + 1) - 1", Sql(customers.Where(c => c.Name.IndexOf("n", 1) > 0)));
            Assert.Contains("REPLICATE(", Sql(customers.Where(c => c.Name.PadLeft(5, '*') == "**Ann")));
            Assert.Contains("STUFF([t0].[Name]", Sql(customers.Where(c => c.Name.Insert(1, "x") == "Axnn")));
            Assert.Contains("LEFT([t0].[Name]", Sql(customers.Where(c => c.Name.Remove(1) == "A")));
            Assert.Contains("LOG(", Sql(customers.Where(c => Math.Log(c.CustomerId) > 0)));
            Assert.Contains("EXP(", Sql(customers.Where(c => Math.Exp(c.CustomerId) > 1)));
            Assert.Contains("ROUND(", Sql(customers.Where(c => Math.Truncate(c.CustomerId / 2.0) == 1)));
            Assert.Contains("ATN2(", Sql(customers.Where(c => Math.Atan2(c.CustomerId, 1) > 0)));
            Assert.Contains("CAST(", Sql(customers.Where(c => Convert.ToInt32(c.Rank) > 0)));
            Assert.Contains("DATEADD(millisecond", Sql(dc.GetTable<Meeting>().Where(m => m.StartsOn.AddMilliseconds(5) > m.StartsOn)));
        }

        [Fact]
        public void GroupBy_AWholeEntity_GroupsByIt()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var groups = dc.GetTable<Staff>()
                .GroupBy(s => s.Dept)
                .Select(g => new { g.Key!.Name, Count = g.Count() })
                .ToList();

            var group = Assert.Single(groups);
            Assert.Equal("Ops", group.Name);
            Assert.Equal(2, group.Count);
        }

        [Fact]
        public void SingleByKey_OfATrackedRow_RunsNoQuery()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var ann = dc.Find<Customer>(1)!;

            var log = new StringWriter();
            dc.Log = log;

            Assert.Same(ann, dc.GetTable<Customer>().Single(c => c.CustomerId == 1));
            Assert.Same(ann, dc.GetTable<Customer>().Where(c => c.CustomerId == 1).FirstOrDefault());
            Assert.Equal("", log.ToString());

            // A row the context does not track is queried as usual.
            Assert.Equal("Bob", dc.GetTable<Customer>().Single(c => c.CustomerId == 2).Name);
            Assert.Contains("SELECT", log.ToString());
        }

        [Fact]
        public void CompiledQuery_TakesUpToFifteenArguments()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            var count = CompiledQuery.Compile((TestContext ctx, int a, int b, int c, int d, int e) =>
                ctx.GetTable<Customer>().Count(x => x.CustomerId == a || x.CustomerId == b || x.CustomerId == c || x.CustomerId == d || x.CustomerId == e));

            Assert.Equal(2, count(dc, 1, 3, 7, 8, 9));
        }

        [Fact]
        public void Enum_InATextColumn_IsStoredAndComparedByName()
        {
            using var db = new Db();
            using var dc = new RelationshipContext(db.Connection);

            Assert.Equal(ItemStatus.Active, dc.Items.Single(i => i.Name == "Lamp").Status);

            var retired = dc.Items.Where(i => i.Status == ItemStatus.Retired);
            using (var cmd = dc.GetCommand(retired))
                Assert.Contains(cmd.Parameters.Cast<System.Data.IDataParameter>(), p => Equals(p.Value, "Retired"));
            Assert.Equal("Rug", retired.Single().Name);

            var wanted = new[] { ItemStatus.Draft, ItemStatus.Retired };
            Assert.Equal(new[] { "Desk", "Rug" }, dc.Items.Where(i => wanted.Contains(i.Status)).OrderBy(i => i.Name).Select(i => i.Name).ToArray());

            var vase = new Item { Name = "Vase", Status = ItemStatus.Active };
            dc.Items.InsertOnSubmit(vase);
            dc.SubmitChanges();

            Assert.Equal("Active", dc.ExecuteQuery<string>("SELECT Status FROM Item WHERE ItemId = {0}", vase.ItemId).Single());
        }

        [Fact]
        public void Log_UsesLinqToSqlsFormat_AndTablesAreReused()
        {
            using var db = new Db();
            using var dc = db.NewContext();

            Assert.Same(dc.GetTable<Customer>(), dc.GetTable<Customer>());
            Assert.Same(dc.GetTable<Customer>(), dc.GetTable(typeof(Customer)));

            var log = new StringWriter();
            dc.Log = log;
            dc.GetTable<Customer>().Where(c => c.Region == "East").ToList();

            var text = log.ToString();
            Assert.Contains("[Region] = @p0", text);
            Assert.Contains("-- @p0: Input ", text);
            Assert.Contains("[East]", text);
            Assert.Contains("-- Context: Serios.Core Model: AttributedMetaModel Build: 3.0.0", text);
        }
    }
}
