using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.Data.Sqlite;

namespace Serios.Core.Tests
{
    [Table("Customer")]
    public class Customer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        public string Name { get; set; } = "";
        public string? Region { get; set; }
        public bool Active { get; set; }
        public int? Rank { get; set; }
    }

    [Table("OrderHeader")]
    public class OrderHeader : BaseEntity
    {
        [Key] public int OrderId { get; set; }
        public int? CustomerId { get; set; }
        public decimal Total { get; set; }

        private Customer? _customer;

        [ForeignKey("CustomerId")]
        public Customer? Customer
        {
            get => _customer;
            set { _customer = value; CustomerId = value?.CustomerId; }
        }
    }

    [Table("Widget")]
    public class Widget : BaseEntity
    {
        [Key] public int WidgetId { get; set; }
        public string Name { get; set; } = "";
        [Timestamp] public int Version { get; set; }    // the version member: a trigger bumps it on every update
    }

    /// <summary>The Customer table with concurrency checking switched off for every column: last writer wins.</summary>
    [Table("Customer")]
    public class LastWriterCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        [UpdateCheck(UpdateCheck.Never)] public string Name { get; set; } = "";
        [UpdateCheck(UpdateCheck.Never)] public string? Region { get; set; }
        [UpdateCheck(UpdateCheck.Never)] public bool Active { get; set; }
        [UpdateCheck(UpdateCheck.Never)] public int? Rank { get; set; }
    }

    /// <summary>The Customer table with every column checked only when this entity has changed it.</summary>
    [Table("Customer")]
    public class MergeCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        [UpdateCheck(UpdateCheck.WhenChanged)] public string Name { get; set; } = "";
        [UpdateCheck(UpdateCheck.WhenChanged)] public string? Region { get; set; }
        [UpdateCheck(UpdateCheck.WhenChanged)] public bool Active { get; set; }
        [UpdateCheck(UpdateCheck.WhenChanged)] public int? Rank { get; set; }
    }

    /// <summary>The Customer table checked on Name alone, marked the DataAnnotations way.</summary>
    [Table("Customer")]
    public class CheckedCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        [ConcurrencyCheck] public string Name { get; set; } = "";
        [UpdateCheck(UpdateCheck.Never)] public string? Region { get; set; }
        [UpdateCheck(UpdateCheck.Never)] public bool Active { get; set; }
        [UpdateCheck(UpdateCheck.Never)] public int? Rank { get; set; }
    }

    /// <summary>
    /// A table with a non-key column the database maintains: Rev gets a
    /// default on insert and a trigger bumps it on every update.
    /// </summary>
    [Table("Stamped")]
    public class Stamped : BaseEntity
    {
        [Key] public int StampedId { get; set; }
        public string Name { get; set; } = "";

        [DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public int Rev { get; set; }
    }

    /// <summary>
    /// Nullable columns behind properties that are given a non-null value in
    /// code, so a test can tell "loaded as NULL" from "left at the initializer".
    /// </summary>
    [Table("Profile")]
    public class Profile : BaseEntity
    {
        [Key] public int ProfileId { get; set; }
        public string? Nickname { get; set; } = "";
        public int? Score { get; set; } = 5;
    }

    /// <summary>
    /// Maps the Customer table with Rank as a non-nullable int, although the
    /// column allows NULL - the mapping mistake a load should report.
    /// </summary>
    [Table("Customer")]
    public class StrictCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        public string Name { get; set; } = "";
        public string? Region { get; set; }
        public bool Active { get; set; }
        public int Rank { get; set; }
    }

    /// <summary>
    /// The "one" side of a relationship in LINQ to SQL's shape: the EntitySet
    /// is created in the constructor with its fix-up, and the context gives
    /// it its source when the entity is loaded.
    /// </summary>
    [Table("Team")]
    public class Team : BaseEntity
    {
        private readonly EntitySet<Player> _players;

        public Team()
        {
            _players = new EntitySet<Player>(onAdd: x => x.Team = this, onRemove: x => x.Team = null);
        }

        [Key] public int TeamId { get; set; }
        public string Name { get; set; } = "";

        public EntitySet<Player> Players
        {
            get => _players;
            set => _players.Assign(value);
        }
    }

    /// <summary>
    /// The "many" side in LINQ to SQL's shape: an EntityRef field the context
    /// gives its source, and a setter that does the fix-up.
    /// </summary>
    [Table("Player")]
    public class Player : BaseEntity
    {
        [Key] public int PlayerId { get; set; }
        public int? TeamId { get; set; }
        public string Name { get; set; } = "";

        private EntityRef<Team> _teamRef;

        [ForeignKey(nameof(TeamId))]
        public Team? Team
        {
            get => _teamRef.Entity;
            set
            {
                var previous = _teamRef.Entity;
                if (ReferenceEquals(previous, value) && _teamRef.HasLoadedOrAssignedValue) return;

                if (previous != null)
                {
                    _teamRef.Entity = null;
                    previous.Players.Remove(this);
                }

                _teamRef.Entity = value;

                if (value != null)
                {
                    value.Players.Add(this);
                    TeamId = value.TeamId;
                }
                else
                {
                    TeamId = null;
                }
            }
        }
    }

    /// <summary>
    /// A child whose navigation is a plain auto-property: nothing in the
    /// class copies the parent's key into the FK scalar.
    /// </summary>
    [Table("Note")]
    public class Note : BaseEntity
    {
        [Key] public int NoteId { get; set; }
        public int TeamId { get; set; }
        public string Text { get; set; } = "";

        [ForeignKey(nameof(TeamId))]
        public Team? Team { get; set; }
    }

    /// <summary>The parent in a relationship the database ENFORCES with a foreign key constraint.</summary>
    [Table("Dept")]
    public class Dept : BaseEntity
    {
        [Key] public int DeptId { get; set; }
        public string Name { get; set; } = "";
    }

    /// <summary>
    /// The child in the enforced relationship: Staff.DeptId must always name
    /// an existing Dept row, so statements run in the wrong order fail.
    /// </summary>
    [Table("Staff")]
    public class Staff : BaseEntity
    {
        [Key] public int StaffId { get; set; }
        public int DeptId { get; set; }
        public string Name { get; set; } = "";

        [ForeignKey(nameof(DeptId))]
        public Dept? Dept { get; set; }
    }

    /// <summary>An entity that refers to another row of its own table.</summary>
    [Table("Node")]
    public class Node : BaseEntity
    {
        [Key] public int NodeId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; } = "";

        [ForeignKey(nameof(ParentId))]
        public Node? Parent { get; set; }
    }

    /// <summary>Stored in the Customer table's integer Rank column.</summary>
    public enum Tier
    {
        None = 0,
        Silver = 1,
        Gold = 3
    }

    /// <summary>
    /// The Customer table on an entity that also carries properties which are
    /// NOT columns: collections, a dictionary, an object, and a [NotMapped]
    /// value a query can fill in.
    /// </summary>
    [Table("Customer")]
    public class RichCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        public string Name { get; set; } = "";
        public string? Region { get; set; }
        public bool Active { get; set; }
        public Tier? Rank { get; set; }

        public List<string> Tags { get; set; } = new();
        public ICollection<OrderHeader>? Orders { get; set; }
        public Dictionary<string, string>? Extra { get; set; }
        public object? Anything { get; set; }

        [NotMapped] public int OrderCount { get; set; }
    }

    /// <summary>The Customer table with a column on a non-scalar property, declared with [Column].</summary>
    [Table("Customer")]
    public class ForcedCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        public string Name { get; set; } = "";
        public bool Active { get; set; }
        public int? Rank { get; set; }

        [Column] public object? Region { get; set; }
    }

    /// <summary>The Customer table through properties whose names differ from the columns.</summary>
    [Table("Customer")]
    public class RenamedCustomer : BaseEntity
    {
        [Key, Column("CustomerId")] public int Id { get; set; }
        [Column("Name")] public string FullName { get; set; } = "";
        [Column("Region")] public string? Area { get; set; }
        public bool Active { get; set; }
        [Column("Rank")] public int? Position { get; set; }
    }

    /// <summary>A table and columns named with SQL reserved words.</summary>
    [Table("Order")]
    public class ReservedOrder : BaseEntity
    {
        [Key] public int OrderId { get; set; }
        public string Group { get; set; } = "";
        public int Select { get; set; }
    }

    /// <summary>A plain, non-entity result type for ExecuteQuery.</summary>
    public class CustomerSummary
    {
        public string Name { get; set; } = "";
        public int? Rank { get; set; }
        public string Unused { get; set; } = "untouched";
    }

    /// <summary>A parent with a two-column key.</summary>
    [Table("Shelf")]
    public class Shelf : BaseEntity
    {
        [Key] public int Aisle { get; set; }
        [Key] public int Bay { get; set; }
        public string Label { get; set; } = "";
    }

    /// <summary>A child with a two-column foreign key and a plain navigation property.</summary>
    [Table("Bin")]
    public class Bin : BaseEntity
    {
        [Key] public int BinId { get; set; }
        public int? ShelfAisle { get; set; }
        public int? ShelfBay { get; set; }
        public string Name { get; set; } = "";

        [ForeignKey("ShelfAisle,ShelfBay")]
        public Shelf? Shelf { get; set; }
    }

    /// <summary>The root of a single-table inheritance hierarchy.</summary>
    [Table("Animal")]
    [InheritanceMapping(Code = "A", Type = typeof(Animal), IsDefault = true)]
    [InheritanceMapping(Code = "C", Type = typeof(Cat))]
    [InheritanceMapping(Code = "D", Type = typeof(Dog))]
    public class Animal : BaseEntity
    {
        [Key] public int AnimalId { get; set; }
        [Discriminator] public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
    }

    /// <summary>A parent whose children are removed through its collections.</summary>
    [Table("Folder")]
    public class Folder : BaseEntity
    {
        [Key] public int FolderId { get; set; }
        public string Name { get; set; } = "";

        private EntitySet<Doc>? _docs;
        private EntitySet<Memo>? _memos;

        public EntitySet<Doc> Docs
        {
            get => _docs ??= new EntitySet<Doc>(
                () => DataContext?.Where<Doc>(d => d.FolderId == FolderId) ?? Enumerable.Empty<Doc>(),
                onAdd: d => d.Folder = this,
                onRemove: d => d.Folder = null);
            set => Docs.Assign(value);
        }

        public EntitySet<Memo> Memos
        {
            get => _memos ??= new EntitySet<Memo>(
                () => DataContext?.Where<Memo>(m => m.FolderId == FolderId) ?? Enumerable.Empty<Memo>(),
                onAdd: m => m.Folder = this,
                onRemove: m => m.Folder = null);
            set => Memos.Assign(value);
        }
    }

    /// <summary>A child with a required foreign key, deleted when removed from its folder.</summary>
    [Table("Doc")]
    public class Doc : BaseEntity
    {
        [Key] public int DocId { get; set; }
        public int FolderId { get; set; }
        public string Title { get; set; } = "";

        // A reference with a loader of its own, which the context leaves alone.
        private EntityRef<Folder> _folderRef;

        public Doc()
        {
            _folderRef = new EntityRef<Folder>(() => DataContext?.Find<Folder>(FolderId));
        }

        [ForeignKey(nameof(FolderId)), DeleteOnNull]
        public Folder? Folder
        {
            get => _folderRef.Entity;
            set
            {
                var previous = _folderRef.Entity;
                if (ReferenceEquals(previous, value) && _folderRef.HasLoadedOrAssignedValue) return;

                if (previous != null)
                {
                    _folderRef.Entity = null;
                    previous.Docs.Remove(this);
                }

                _folderRef.Entity = value;

                if (value != null)
                {
                    FolderId = value.FolderId;
                    value.Docs.Add(this);
                }
                else
                {
                    FolderId = default;
                }
            }
        }
    }

    /// <summary>A child with a required foreign key and no [DeleteOnNull].</summary>
    [Table("Memo")]
    public class Memo : BaseEntity
    {
        [Key] public int MemoId { get; set; }
        public int FolderId { get; set; }
        public string Text { get; set; } = "";

        private EntityRef<Folder> _folderRef;

        [ForeignKey(nameof(FolderId))]
        public Folder? Folder
        {
            get => _folderRef.Entity;
            set
            {
                var previous = _folderRef.Entity;
                if (ReferenceEquals(previous, value) && _folderRef.HasLoadedOrAssignedValue) return;

                if (previous != null)
                {
                    _folderRef.Entity = null;
                    previous.Memos.Remove(this);
                }

                _folderRef.Entity = value;

                if (value != null)
                {
                    FolderId = value.FolderId;
                    value.Memos.Add(this);
                }
                else
                {
                    FolderId = default;
                }
            }
        }
    }

    /// <summary>The Customer table, on an entity that records its lifecycle hooks.</summary>
    [Table("Customer")]
    public class HookedCustomer : BaseEntity
    {
        [Key] public int CustomerId { get; set; }
        public string Name { get; set; } = "";
        public string? Region { get; set; }
        public bool Active { get; set; }
        public int? Rank { get; set; }

        [NotMapped] public int CreatedCalls { get; private set; }
        [NotMapped] public int LoadedCalls { get; private set; }
        [NotMapped] public List<ChangeAction> Validated { get; } = new();

        protected override void OnCreated() => CreatedCalls++;

        protected override void OnLoaded() => LoadedCalls++;

        protected override void OnValidate(ChangeAction action)
        {
            Validated.Add(action);
            if (action != ChangeAction.Delete && Name.Length == 0)
                throw new InvalidOperationException("A customer needs a name.");
        }
    }

    /// <summary>A context with its own insert, update and delete logic for Customer.</summary>
    public class OverridingContext : TestContext
    {
        public OverridingContext(System.Data.IDbConnection connection) : base(connection) { }

        public List<string> Calls { get; } = new();

        private void InsertCustomer(Customer customer)
        {
            Calls.Add("insert " + customer.Name);
            customer.Region ??= "Unset";
            ExecuteDynamicInsert(customer);
        }

        private void UpdateCustomer(Customer customer)
        {
            Calls.Add("update " + customer.Name);
            ExecuteDynamicUpdate(customer);
        }

        // A soft delete: the row stays, marked inactive.
        private void DeleteCustomer(Customer customer)
        {
            Calls.Add("delete " + customer.Name);
            ExecuteCommand("UPDATE Customer SET Active = 0 WHERE CustomerId = {0}", customer.CustomerId);
        }

        public void CallDynamicInsertOutsideSubmit(Customer customer) => ExecuteDynamicInsert(customer);
    }

    /// <summary>An entity with a date column, for the date functions of queries.</summary>
    [Table("Meeting")]
    public class Meeting : BaseEntity
    {
        [Key] public int MeetingId { get; set; }
        public string Name { get; set; } = "";
        public DateTime StartsOn { get; set; }
    }

    /// <summary>A derived class stored in the root's table.</summary>
    public class Cat : Animal
    {
        public int? Lives { get; set; }
    }

    /// <summary>Another derived class stored in the root's table.</summary>
    public class Dog : Animal
    {
        public bool? CanFetch { get; set; }
    }

    /// <summary>A DataContext over in-memory SQLite (SQLite reads back keys with last_insert_rowid()).</summary>
    public class TestContext : DataContext
    {
        public TestContext(System.Data.IDbConnection connection, bool ownsConnection = false) : base(connection, ownsConnection) { }
        protected override string GetGeneratedKeySql() => "SELECT last_insert_rowid()";
        protected override string GetRowCountSql() => "SELECT changes()";

        /// <summary>
        /// Saves are not batched unless a test asks for it (BatchSize), so the tests that read the SQL log see one
        /// statement per row. To run the whole suite with batching, set the environment variable
        /// SERIOS_TEST_BATCHSIZE to a number above 1; tests that compare the SQL text may then differ.
        /// </summary>
        public static int TestBatchSize { get; } =
            int.TryParse(Environment.GetEnvironmentVariable("SERIOS_TEST_BATCHSIZE"), out var size) && size > 0 ? size : 1;

        protected override int DefaultBatchSize => TestBatchSize;

        /// <summary>SQLite pages with LIMIT / OFFSET rather than TOP and OFFSET ... FETCH.</summary>
        protected override string FormatSelect(string selectList, bool distinct, string fromAndWhere, string? orderBy, int skip, int? take)
        {
            var sql = "SELECT " + (distinct ? "DISTINCT " : "") + selectList + " " + fromAndWhere;

            if (orderBy is not null)
                sql += " ORDER BY " + orderBy;

            if (take is not null || skip > 0)
                sql += " LIMIT " + (take ?? -1) + " OFFSET " + skip;

            return sql;
        }

        /// <summary>SQLite's names for the string and date functions that differ from SQL Server's.</summary>
        protected override string FormatFunction(SqlFunction function, IReadOnlyList<string> arguments)
        {
            string A(int i) => arguments[i];
            string Part(string format) => "CAST(strftime('" + format + "', " + A(0) + ") AS INTEGER)";
            string Add(string unit) => "datetime(" + A(0) + ", printf('%+d " + unit + "', " + A(1) + "))";

            return function switch
            {
                SqlFunction.Concat => "(" + string.Join(" || ", arguments) + ")",
                SqlFunction.Length => "LENGTH(" + A(0) + ")",
                SqlFunction.Substring => arguments.Count > 2
                    ? "SUBSTR(" + A(0) + ", (" + A(1) + ") + 1, " + A(2) + ")"
                    : "SUBSTR(" + A(0) + ", (" + A(1) + ") + 1)",
                SqlFunction.IndexOf => "(INSTR(" + A(0) + ", " + A(1) + ") - 1)",
                SqlFunction.Year => Part("%Y"),
                SqlFunction.Month => Part("%m"),
                SqlFunction.Day => Part("%d"),
                SqlFunction.Hour => Part("%H"),
                SqlFunction.Minute => Part("%M"),
                SqlFunction.Second => Part("%S"),
                SqlFunction.DayOfYear => Part("%j"),
                SqlFunction.Date => "datetime(date(" + A(0) + "))",
                SqlFunction.AddYears => Add("years"),
                SqlFunction.AddMonths => Add("months"),
                SqlFunction.AddDays => Add("days"),
                SqlFunction.AddHours => Add("hours"),
                SqlFunction.AddMinutes => Add("minutes"),
                SqlFunction.AddSeconds => Add("seconds"),
                SqlFunction.Now => "datetime('now', 'localtime')",
                SqlFunction.UtcNow => "datetime('now')",
                SqlFunction.Today => "datetime(date('now', 'localtime'))",
                SqlFunction.DayOfWeek => Part("%w"),
                SqlFunction.TimeOfDay => "time(" + A(0) + ")",
                SqlFunction.DateDiffDay => "CAST(julianday(date(" + A(1) + ")) - julianday(date(" + A(0) + ")) AS INTEGER)",
                SqlFunction.DateTimeDifference => "CAST(ROUND((julianday(" + A(0) + ") - julianday(" + A(1) + ")) * 86400000) AS INTEGER)",
                SqlFunction.ToText => "CAST(" + A(0) + " AS TEXT)",
                _ => base.FormatFunction(function, arguments),
            };
        }
    }

    /// <summary>
    /// Wraps a SQLite connection and records what a DataContext does to it:
    /// how often it is opened and closed, whether a local transaction is
    /// begun, and which ambient transactions it is enlisted in. SQLite itself
    /// takes no part in a TransactionScope, so the enlistment is only
    /// recorded - which is all the tests need to see.
    /// </summary>
    public sealed class RecordingConnection : System.Data.Common.DbConnection
    {
        private readonly SqliteConnection _inner;

        public RecordingConnection(SqliteConnection inner) => _inner = inner;

        public int OpenCount { get; private set; }
        public int CloseCount { get; private set; }
        public int BeginTransactionCount { get; private set; }
        public List<System.Transactions.Transaction?> Enlistments { get; } = new();

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString
        {
            get => _inner.ConnectionString;
            set => _inner.ConnectionString = value;
        }

        public override string Database => _inner.Database;
        public override string DataSource => _inner.DataSource;
        public override string ServerVersion => _inner.ServerVersion;
        public override System.Data.ConnectionState State => _inner.State;

        public override void ChangeDatabase(string databaseName) => _inner.ChangeDatabase(databaseName);

        public override void Open()
        {
            OpenCount++;
            _inner.Open();
        }

        public override void Close()
        {
            CloseCount++;
            _inner.Close();
        }

        public override void EnlistTransaction(System.Transactions.Transaction? transaction) => Enlistments.Add(transaction);

        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel)
        {
            BeginTransactionCount++;
            return _inner.BeginTransaction(isolationLevel);
        }

        /// <summary>Every command created through this connection.</summary>
        public List<System.Data.Common.DbCommand> Commands { get; } = new();

        protected override System.Data.Common.DbCommand CreateDbCommand()
        {
            var command = _inner.CreateCommand();
            Commands.Add(command);
            return command;
        }
    }

    /// <summary>
    /// A connection that runs no SQL: each command it creates returns the
    /// scripted result sets, RETURN value and OUTPUT values, and records
    /// what was sent. Used to test stored-procedure calls, which SQLite has no
    /// equivalent of.
    /// </summary>
    public sealed class ScriptedConnection : System.Data.Common.DbConnection
    {
        private System.Data.ConnectionState _state = System.Data.ConnectionState.Closed;

        /// <summary>The result sets every command returns, in order.</summary>
        public List<System.Data.DataTable> ResultSets { get; } = new();

        /// <summary>The value the RETURN-value parameter receives.</summary>
        public object? ReturnValue { get; set; }

        /// <summary>The value each OUTPUT parameter receives, by parameter name.</summary>
        public Dictionary<string, object?> OutputValues { get; } = new();

        /// <summary>Every command executed through this connection.</summary>
        public List<ScriptedCommand> Commands { get; } = new();

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = "";
        public override string Database => "scripted";
        public override string DataSource => "scripted";
        public override string ServerVersion => "1.0";
        public override System.Data.ConnectionState State => _state;

        public override void ChangeDatabase(string databaseName) { }
        public override void Open() => _state = System.Data.ConnectionState.Open;
        public override void Close() => _state = System.Data.ConnectionState.Closed;

        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) =>
            throw new NotSupportedException();

        protected override System.Data.Common.DbCommand CreateDbCommand() => new ScriptedCommand(this);
    }

    /// <summary>A command of a <see cref="ScriptedConnection"/>.</summary>
    public sealed class ScriptedCommand : System.Data.Common.DbCommand
    {
        private readonly ScriptedConnection _owner;
        private readonly System.Data.Common.DbParameterCollection _parameters = new Microsoft.Data.SqlClient.SqlCommand().Parameters;

        public ScriptedCommand(ScriptedConnection owner) => _owner = owner;

        /// <summary>The value of each parameter when the command was executed, by name.</summary>
        public Dictionary<string, object?> SentValues { get; } = new();

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; } = 30;
        public override System.Data.CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override System.Data.UpdateRowSource UpdatedRowSource { get; set; }
        protected override System.Data.Common.DbConnection? DbConnection { get; set; }
        protected override System.Data.Common.DbParameterCollection DbParameterCollection => _parameters;
        protected override System.Data.Common.DbTransaction? DbTransaction { get; set; }

        public override void Cancel() { }
        public override void Prepare() { }

        protected override System.Data.Common.DbParameter CreateDbParameter() => new Microsoft.Data.SqlClient.SqlParameter();

        public override int ExecuteNonQuery()
        {
            Apply();
            return 0;
        }

        public override object? ExecuteScalar()
        {
            Apply();
            var first = _owner.ResultSets.FirstOrDefault();
            return first is null || first.Rows.Count == 0 ? null : first.Rows[0][0];
        }

        protected override System.Data.Common.DbDataReader ExecuteDbDataReader(System.Data.CommandBehavior behavior)
        {
            Apply();
            var tables = _owner.ResultSets.Count == 0
                ? new[] { new System.Data.DataTable() }
                : _owner.ResultSets.ToArray();
            return new System.Data.DataTableReader(tables);
        }

        /// <summary>Records what was sent, then fills in the RETURN and OUTPUT values.</summary>
        private void Apply()
        {
            _owner.Commands.Add(this);

            foreach (System.Data.Common.DbParameter p in _parameters)
            {
                SentValues[p.ParameterName] = p.Value;

                if (p.Direction == System.Data.ParameterDirection.ReturnValue)
                    p.Value = _owner.ReturnValue ?? DBNull.Value;
                else if (p.Direction != System.Data.ParameterDirection.Input && _owner.OutputValues.TryGetValue(p.ParameterName, out var value))
                    p.Value = value ?? DBNull.Value;
            }
        }
    }

    /// <summary>The status of an item, stored in a text column by name.</summary>
    public enum ItemStatus
    {
        Draft,
        Active,
        Retired,
    }

    /// <summary>
    /// A parent whose collection has no navigation property back on the
    /// child: [ForeignKey] on the collection names the child's foreign key.
    /// Its Code is a unique key other rows refer to.
    /// </summary>
    [Table("Shop")]
    public class Shop : BaseEntity
    {
        private readonly EntitySet<Item> _items = new EntitySet<Item>();

        [Key] public int ShopId { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";

        [ForeignKey(nameof(Item.ShopId))]
        public EntitySet<Item> Items
        {
            get => _items;
            set => _items.Assign(value);
        }
    }

    /// <summary>
    /// A child in a collection with no navigation property back, that also
    /// refers to a shop by its Code rather than its key, and stores an enum
    /// in a text column.
    /// </summary>
    [Table("Item")]
    public class Item : BaseEntity
    {
        [Key] public int ItemId { get; set; }
        public int? ShopId { get; set; }
        public string? ShopCode { get; set; }
        public string Name { get; set; } = "";

        [Column(TypeName = "nvarchar(20)")]
        public ItemStatus Status { get; set; }

        private EntityRef<Shop> _codedShop;

        [ForeignKey(nameof(ShopCode)), OtherKey(nameof(Shop.Code))]
        public Shop? CodedShop
        {
            get => _codedShop.Entity;
            set
            {
                _codedShop.Entity = value;
                ShopCode = value?.Code;
            }
        }
    }

    /// <summary>The parent's side of a one-to-one relationship.</summary>
    [Table("Person")]
    public class Person : BaseEntity
    {
        [Key] public int PersonId { get; set; }
        public string Name { get; set; } = "";

        private EntityRef<Passport> _passport;

        [InverseProperty("Holder")]
        public Passport? Passport
        {
            get => _passport.Entity;
            set => _passport.Entity = value;
        }
    }

    /// <summary>The side of a one-to-one relationship that holds the foreign key.</summary>
    [Table("Passport")]
    public class Passport : BaseEntity
    {
        [Key] public int PassportId { get; set; }
        public int PersonId { get; set; }
        public string Number { get; set; } = "";

        private EntityRef<Person> _holder;

        [ForeignKey(nameof(PersonId))]
        public Person? Holder
        {
            get => _holder.Entity;
            set
            {
                _holder.Entity = value;
                if (value != null)
                    PersonId = value.PersonId;
            }
        }
    }

    /// <summary>
    /// The Player table in the shape LINQ to SQL's designer generates: the
    /// foreign key's setter refuses a change while the navigation property
    /// holds a value, and the setters count their calls, so a test can see
    /// that loading and saving write the fields instead.
    /// </summary>
    [Table("Player")]
    public class GuardedPlayer : BaseEntity
    {
        private int? _TeamId;
        private string _Name = "";
        private EntityRef<Team> _Team;

        [Key] public int PlayerId { get; set; }

        public int? TeamId
        {
            get => _TeamId;
            set
            {
                if (_Team.HasLoadedOrAssignedValue)
                    throw new ForeignKeyReferenceAlreadyHasValueException();

                _TeamId = value;
                SetterCalls++;
            }
        }

        public string Name
        {
            get => _Name;
            set
            {
                _Name = value;
                SetterCalls++;
            }
        }

        [NotMapped] public int SetterCalls { get; private set; }

        [ForeignKey(nameof(TeamId))]
        public Team? Team
        {
            get => _Team.Entity;
            set
            {
                _Team.Entity = value;
                _TeamId = value?.TeamId;
            }
        }
    }

    /// <summary>The Customer table with a read-only Name, mapped through the field behind it.</summary>
    [Table("Customer")]
    public class ReadOnlyNameCustomer : BaseEntity
    {
        private string _name = "";

        [Key] public int CustomerId { get; set; }

        [Column, Storage(nameof(_name))]
        public string Name => _name;

        public string? Region { get; set; }
        public bool Active { get; set; }
        public int? Rank { get; set; }
    }

    /// <summary>A context that declares the relationship tables above, for Mapping and CreateDatabase.</summary>
    public class RelationshipContext : TestContext
    {
        public RelationshipContext(System.Data.IDbConnection connection) : base(connection) { }

        public EntityTable<Shop> Shops => GetTable<Shop>();
        public EntityTable<Item> Items => GetTable<Item>();
        public EntityTable<Person> People => GetTable<Person>();
    }

    /// <summary>A context that adds to every save, and records being disposed.</summary>
    public class AuditingContext : TestContext
    {
        public AuditingContext(System.Data.IDbConnection connection) : base(connection) { }

        public int Saves { get; private set; }
        public bool DisposedWith { get; private set; }

        public override void SubmitChanges(ConflictMode failureMode)
        {
            Saves++;
            foreach (var customer in GetChangeSet().Updates.OfType<Customer>())
                customer.Region = "Audited";

            base.SubmitChanges(failureMode);
        }

        protected override void Dispose(bool disposing)
        {
            DisposedWith = disposing;
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// A context that declares its tables, as LINQ to SQL's generated
    /// contexts do, for Mapping and CreateDatabase. Its server connection can
    /// be replaced with a scripted one.
    /// </summary>
    public class MappedContext : TestContext
    {
        public MappedContext(System.Data.IDbConnection connection) : base(connection) { }

        public ITable<OrderHeader>? Orders = null;

        public EntityTable<Folder> Folders => GetTable<Folder>();
        public EntityTable<Animal> Animals => GetTable<Animal>();
        public EntityTable<Bin> Bins => GetTable<Bin>();
        public EntityTable<Widget> Widgets => GetTable<Widget>();

        /// <summary>Creates the connection CreateDatabase, DeleteDatabase and DatabaseExists run on; null for the default.</summary>
        public Func<System.Data.IDbConnection>? ServerConnection { get; set; }

        protected override System.Data.IDbConnection CreateServerConnection() =>
            ServerConnection?.Invoke() ?? base.CreateServerConnection();
    }

    /// <summary>A context over a SQL Server connection string that is never opened.</summary>
    public class SqlServerContext : DataContext
    {
        public SqlServerContext(string connectionString) : base(connectionString) { }

        public System.Data.IDbConnection Server() => CreateServerConnection();
    }

    /// <summary>A context with [Function] procedure and function methods.</summary>
    public class FunctionContext : TestContext
    {
        public FunctionContext(System.Data.IDbConnection connection) : base(connection) { }

        public EntityTable<Customer> Customers => GetTable<Customer>();

        [Function(Name = "dbo.GetCustomers")]
        public ISingleResult<Customer> GetCustomers([Parameter(Name = "Region", DbType = "NVarChar(20)")] string? region, ref int? count)
        {
            var result = ExecuteMethodCall(this, (System.Reflection.MethodInfo)System.Reflection.MethodBase.GetCurrentMethod()!, region, count);
            count = (int?)result.GetParameterValue(1);
            return (ISingleResult<Customer>)result.ReturnValue!;
        }

        [Function(Name = "dbo.Archive")]
        public int Archive(int days, out string? message)
        {
            var result = ExecuteMethodCall(this, (System.Reflection.MethodInfo)System.Reflection.MethodBase.GetCurrentMethod()!, days, null);
            message = (string?)result.GetParameterValue(1);
            return (int)result.ReturnValue!;
        }

        [Function(Name = "dbo.Report")]
        [ResultType(typeof(Customer))]
        [ResultType(typeof(CustomerSummary))]
        public IMultipleResults Report(string region) =>
            (IMultipleResults)ExecuteMethodCall(this, (System.Reflection.MethodInfo)System.Reflection.MethodBase.GetCurrentMethod()!, region).ReturnValue!;

        [Function(Name = "dbo.CustomersIn", IsComposable = true)]
        public IQueryable<Customer> CustomersIn(string region) =>
            CreateMethodCallQuery<Customer>(this, (System.Reflection.MethodInfo)System.Reflection.MethodBase.GetCurrentMethod()!, region);

        [Function(Name = "dbo.Summaries", IsComposable = true)]
        public IQueryable<CustomerSummary> Summaries(int? top) =>
            CreateMethodCallQuery<CustomerSummary>(this, (System.Reflection.MethodInfo)System.Reflection.MethodBase.GetCurrentMethod()!, top);

        [Function(Name = "Twice", IsComposable = true)]
        public long? Twice(long? value) =>
            (long?)ExecuteMethodCall(this, (System.Reflection.MethodInfo)System.Reflection.MethodBase.GetCurrentMethod()!, value).ReturnValue;

        public void NotAFunction()
        {
        }
    }

    public sealed class Db : IDisposable
    {
        private readonly string _connectionString;

        public SqliteConnection Connection { get; }

        public Db() : this(shared: false)
        {
        }

        /// <summary>
        /// Creates the test database. With <paramref name="shared"/> it is a
        /// named in-memory database that further connections can open, and
        /// that survives those connections closing for as long as this
        /// object keeps its own connection open - which is what a test of
        /// connection open/close behaviour needs.
        /// </summary>
        public Db(bool shared)
        {
            _connectionString = shared
                ? $"Data Source=serios-{Guid.NewGuid():N};Mode=Memory;Cache=Shared"
                : "Data Source=:memory:";

            Connection = new SqliteConnection(_connectionString);
            Connection.Open();
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = @"
                PRAGMA foreign_keys = ON;
                CREATE TABLE Customer (CustomerId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Region TEXT NULL, Active INTEGER NOT NULL, Rank INTEGER NULL);
                CREATE TABLE OrderHeader (OrderId INTEGER PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NULL, Total NUMERIC NOT NULL);
                CREATE TABLE Widget (WidgetId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Version INTEGER NOT NULL DEFAULT 1);
                CREATE TRIGGER widget_version AFTER UPDATE OF Name ON Widget BEGIN UPDATE Widget SET Version = Version + 1 WHERE WidgetId = NEW.WidgetId; END;
                CREATE TABLE Profile (ProfileId INTEGER PRIMARY KEY AUTOINCREMENT, Nickname TEXT NULL, Score INTEGER NULL);
                INSERT INTO Customer (Name, Region, Active, Rank) VALUES ('Ann','East',1,1),('Bob','West',0,NULL),('Cy','East',1,3);
                CREATE TABLE Team (TeamId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL);
                CREATE TABLE Player (PlayerId INTEGER PRIMARY KEY AUTOINCREMENT, TeamId INTEGER NULL, Name TEXT NOT NULL);
                CREATE TABLE Note (NoteId INTEGER PRIMARY KEY AUTOINCREMENT, TeamId INTEGER NOT NULL, Text TEXT NOT NULL);
                INSERT INTO Profile (Nickname, Score) VALUES (NULL, NULL),('Zed', 7);
                CREATE TABLE Dept (DeptId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL);
                CREATE TABLE Staff (StaffId INTEGER PRIMARY KEY AUTOINCREMENT, DeptId INTEGER NOT NULL REFERENCES Dept (DeptId), Name TEXT NOT NULL);
                CREATE TABLE Node (NodeId INTEGER PRIMARY KEY AUTOINCREMENT, ParentId INTEGER NULL, Name TEXT NOT NULL);
                CREATE TABLE Stamped (StampedId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Rev INTEGER NOT NULL DEFAULT 7);
                CREATE TRIGGER stamped_rev AFTER UPDATE OF Name ON Stamped BEGIN UPDATE Stamped SET Rev = Rev + 1 WHERE StampedId = NEW.StampedId; END;
                CREATE TABLE [Order] ([OrderId] INTEGER PRIMARY KEY AUTOINCREMENT, [Group] TEXT NOT NULL, [Select] INTEGER NOT NULL);
                INSERT INTO Dept (Name) VALUES ('Ops'),('Dev');
                INSERT INTO Staff (DeptId, Name) VALUES (1, 'Sam'),(1, 'Kim');
                INSERT INTO Team (Name) VALUES ('Blues');
                INSERT INTO Player (TeamId, Name) VALUES (1, 'Old');
                CREATE TABLE Shelf (Aisle INTEGER NOT NULL, Bay INTEGER NOT NULL, Label TEXT NOT NULL, PRIMARY KEY (Aisle, Bay));
                CREATE TABLE Bin (BinId INTEGER PRIMARY KEY AUTOINCREMENT, ShelfAisle INTEGER NULL, ShelfBay INTEGER NULL, Name TEXT NOT NULL,
                                  FOREIGN KEY (ShelfAisle, ShelfBay) REFERENCES Shelf (Aisle, Bay));
                INSERT INTO Shelf (Aisle, Bay, Label) VALUES (1, 1, 'A1');
                INSERT INTO Bin (ShelfAisle, ShelfBay, Name) VALUES (1, 1, 'Bolts');
                CREATE TABLE Animal (AnimalId INTEGER PRIMARY KEY AUTOINCREMENT, Kind TEXT NOT NULL, Name TEXT NOT NULL, Lives INTEGER NULL, CanFetch INTEGER NULL);
                INSERT INTO Animal (Kind, Name, Lives, CanFetch) VALUES ('C', 'Tom', 9, NULL), ('D', 'Rex', NULL, 1), ('A', 'Generic', NULL, NULL), ('X', 'Mystery', NULL, NULL);
                CREATE TABLE Meeting (MeetingId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, StartsOn TEXT NOT NULL);
                INSERT INTO Meeting (Name, StartsOn) VALUES ('Launch', '2026-03-15 10:30:00'), ('Review', '2026-07-01 09:00:00');
                CREATE TABLE Folder (FolderId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL);
                CREATE TABLE Doc (DocId INTEGER PRIMARY KEY AUTOINCREMENT, FolderId INTEGER NOT NULL REFERENCES Folder (FolderId), Title TEXT NOT NULL);
                CREATE TABLE Memo (MemoId INTEGER PRIMARY KEY AUTOINCREMENT, FolderId INTEGER NOT NULL REFERENCES Folder (FolderId), Text TEXT NOT NULL);
                INSERT INTO Folder (Name) VALUES ('Inbox'), ('Archive');
                INSERT INTO Doc (FolderId, Title) VALUES (1, 'Plan'), (1, 'Notes');
                INSERT INTO Memo (FolderId, Text) VALUES (1, 'Hi');
                CREATE TABLE Shop (ShopId INTEGER PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL UNIQUE, Name TEXT NOT NULL);
                CREATE TABLE Item (ItemId INTEGER PRIMARY KEY AUTOINCREMENT, ShopId INTEGER NULL, ShopCode TEXT NULL, Name TEXT NOT NULL, Status TEXT NOT NULL);
                INSERT INTO Shop (Code, Name) VALUES ('N1', 'North'), ('S1', 'South');
                INSERT INTO Item (ShopId, ShopCode, Name, Status) VALUES (1, 'S1', 'Lamp', 'Active'), (1, NULL, 'Desk', 'Draft'), (2, 'N1', 'Rug', 'Retired');
                CREATE TABLE Person (PersonId INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL);
                CREATE TABLE Passport (PassportId INTEGER PRIMARY KEY AUTOINCREMENT, PersonId INTEGER NOT NULL UNIQUE, Number TEXT NOT NULL);
                INSERT INTO Person (Name) VALUES ('Ada'), ('Ben');
                INSERT INTO Passport (PersonId, Number) VALUES (1, 'P-100');";
            cmd.ExecuteNonQuery();
        }

        public TestContext NewContext() => new TestContext(Connection);

        /// <summary>A new, CLOSED connection to the same database. Only meaningful for a shared database.</summary>
        public SqliteConnection NewClosedConnection() => new SqliteConnection(_connectionString);

        public void Dispose() => Connection.Dispose();
    }
}
