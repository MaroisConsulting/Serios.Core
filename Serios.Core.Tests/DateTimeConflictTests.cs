using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Xunit;

namespace Serios.Core.Tests
{
    /// <summary>The Meeting table again, with the date column declared as datetime2.</summary>
    [Table("Meeting")]
    public class TypedMeeting : BaseEntity
    {
        [Key] public int MeetingId { get; set; }
        public string Name { get; set; } = "";
        [Column(TypeName = "datetime2")] public DateTime StartsOn { get; set; }
    }

    /// <summary>
    /// A DateTime column is sent as datetime2 unless the property says otherwise, so against a SQL Server datetime
    /// column the concurrency check can fail although nobody changed the row. When a conflict happens, the message
    /// names the DateTime columns that were checked without a [Column(TypeName)], so the cause can be found.
    /// These tests run on SQLite and so check the message, not SQL Server's comparison itself.
    /// </summary>
    public class DateTimeConflictTests
    {
        [Fact]
        public void Conflict_OnEntityWithUntypedDateTime_NamesTheColumn()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();
            var a = one.Find<Meeting>(1)!;
            var b = two.Find<Meeting>(1)!;

            a.Name = "Kickoff";
            one.SubmitChanges();

            b.Name = "Other";
            var ex = Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            Assert.StartsWith("Row was not found or was changed by another process since it was loaded.", ex.Message);
            Assert.Contains("Meeting.StartsOn", ex.Message);
            Assert.Contains("[Column(TypeName = \"datetime\")]", ex.Message);
        }

        [Fact]
        public void Conflict_WithSeveralEntities_KeepsTheCountAndAddsTheHint()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();
            var a1 = one.Find<Meeting>(1)!;
            var a2 = one.Find<Meeting>(2)!;
            var b1 = two.Find<Meeting>(1)!;
            var b2 = two.Find<Meeting>(2)!;

            a1.Name = "A1";
            a2.Name = "A2";
            one.SubmitChanges();

            b1.Name = "B1";
            b2.Name = "B2";
            var ex = Assert.Throws<ChangeConflictException>(() => two.SubmitChanges(ConflictMode.ContinueOnConflict));

            Assert.StartsWith("2 of 2 updates failed.", ex.Message);
            Assert.Contains("Meeting.StartsOn", ex.Message);
        }

        [Fact]
        public void Conflict_WhenTheColumnDeclaresItsType_DoesNotBlameIt()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();
            var a = one.Find<TypedMeeting>(1)!;
            var b = two.Find<TypedMeeting>(1)!;

            a.Name = "Kickoff";
            one.SubmitChanges();

            b.Name = "Other";
            var ex = Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            Assert.Equal("Row was not found or was changed by another process since it was loaded.", ex.Message);
        }

        [Fact]
        public void Conflict_OnEntityWithoutDateTimeColumns_KeepsTheStandardMessage()
        {
            using var db = new Db();
            using var one = db.NewContext();
            using var two = db.NewContext();
            var a = one.Find<Customer>(1)!;
            var b = two.Find<Customer>(1)!;

            a.Name = "Annie";
            one.SubmitChanges();

            b.Region = "North";
            var ex = Assert.Throws<ChangeConflictException>(() => two.SubmitChanges());

            Assert.Equal("Row was not found or was changed by another process since it was loaded.", ex.Message);
        }
    }
}
