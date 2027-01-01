using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Serios.Core.Tests.SqlServer
{
    /// <summary>A table whose insert trigger waits two seconds, to show that a save does not hold the thread.</summary>
    [Table("SlowItem")]
    public class SlowItem : BaseEntity
    {
        [Key] public int SlowId { get; set; }
        public string Name { get; set; } = "";
    }
}
