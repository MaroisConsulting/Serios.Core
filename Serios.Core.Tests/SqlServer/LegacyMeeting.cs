using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>The Meeting table with the date column declared as the datetime it is in SQL Server.</summary>
    [Table("Meeting")]
    public class LegacyMeeting : BaseEntity
    {
        [Key] public int MeetingId { get; set; }
        public string Name { get; set; } = "";
        [Column(TypeName = "datetime")] public DateTime StartsOn { get; set; }
    }
}
