using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// Reads the standard <c>System.ComponentModel.DataAnnotations</c> mapping
    /// attributes ([Key], [DatabaseGenerated], [Table], [Column], [Timestamp])
    /// and Serios's own [UpdateCheck] off an entity type. Keeping every attribute lookup in one
    /// place means the mapping rules are defined exactly once.
    /// </summary>
    internal static class EntityMapping
    {
        /// <summary>
        /// The SQL table name for an entity type, quoted (see
        /// <see cref="QuoteIdentifier"/>). Uses [Table] when present -
        /// "[Schema].[Name]" if a Schema is given, otherwise Name with each
        /// dot-separated part quoted (so [Table("Production.ProductCategory")]
        /// works too) - and falls back to the class name when there is no
        /// [Table] at all.
        /// </summary>
        internal static string GetTableName(Type entityType)
        {
            var table = entityType.GetCustomAttribute<TableAttribute>();
            if (table is null) return QuoteIdentifier(entityType.Name);

            if (!string.IsNullOrEmpty(table.Schema))
                return $"{QuoteIdentifier(table.Schema!)}.{QuoteIdentifier(table.Name)}";

            // A name quoted by hand is used as written.
            if (table.Name.IndexOf('[') >= 0)
                return table.Name;

            // [Table("Production.ProductCategory")]: schema and name in one, dot-separated.
            return string.Join(".", table.Name.Split('.').Select(part => QuoteIdentifier(part)));
        }

        /// <summary>
        /// Quotes a table, schema or column name for T-SQL: <c>[Name]</c>, with
        /// any <c>]</c> inside doubled. Every name Serios puts in a statement
        /// goes through here, as in LINQ to SQL, so a reserved word (Order,
        /// Group, Key) or a name with a space in it works as a table or column
        /// name. A name that is already bracketed is returned unchanged.
        /// </summary>
        /// <param name="name">The name to quote.</param>
        internal static string QuoteIdentifier(string name) =>
            name.Length >= 2 && name[0] == '[' && name[name.Length - 1] == ']'
                ? name
                : "[" + name.Replace("]", "]]") + "]";

        /// <summary>
        /// The name of the column a property maps to: the Name given with
        /// [Column("name")], otherwise the property name.
        /// </summary>
        /// <param name="property">The column property.</param>
        internal static string GetColumnName(PropertyInfo property) =>
            property.GetCustomAttribute<ColumnAttribute>()?.Name ?? property.Name;

        /// <summary>True if the property names its column explicitly with [Column("name")].</summary>
        /// <param name="property">The property to test.</param>
        internal static bool HasExplicitColumnName(PropertyInfo property) =>
            property.GetCustomAttribute<ColumnAttribute>()?.Name is not null;

        /// <summary>True if the property carries [Key].</summary>
        internal static bool IsKey(PropertyInfo property) =>
            property.IsDefined(typeof(KeyAttribute), inherit: true);

        /// <summary>
        /// The CLR types a column can be mapped to by convention (see
        /// <see cref="IsScalarType"/>). Enums, and Nullable&lt;T&gt; of any of
        /// these, count as well.
        /// </summary>
        private static readonly HashSet<Type> ScalarTypes = new()
        {
            typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
            typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(float), typeof(double), typeof(decimal),
            typeof(char), typeof(string),
            typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
            typeof(Guid), typeof(byte[]),
#if NET6_0_OR_GREATER
            typeof(DateOnly), typeof(TimeOnly),
#endif
        };

        /// <summary>
        /// True if a CLR type is one a database column holds: a number, bool,
        /// char, string, date/time, Guid, byte[] or enum, or a Nullable&lt;T&gt;
        /// of one of those. A collection, a dictionary, object, or a class or
        /// struct of your own is not - a property of such a type cannot be a
        /// column unless it says so with [Column].
        /// </summary>
        /// <param name="type">The property type to test.</param>
        internal static bool IsScalarType(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsEnum || ScalarTypes.Contains(type);
        }

        /// <summary>
        /// True if a property type is a navigation: another entity, or an
        /// EntitySet&lt;T&gt; of them. A navigation is never a column.
        /// </summary>
        /// <param name="type">The property type to test.</param>
        internal static bool IsNavigationType(Type type) =>
            typeof(BaseEntity).IsAssignableFrom(type) ||
            (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EntitySet<>));

        /// <summary>
        /// True if a property can RECEIVE a value from a result-set column of
        /// its name: it is not a navigation, and either its type is a scalar
        /// one or it is marked [Column]. A [NotMapped] property qualifies -
        /// that is how a query's extra computed column is handed back on an
        /// entity - it is only ever read into, never written to the database.
        /// </summary>
        /// <param name="property">The property to test.</param>
        internal static bool IsLoadableProperty(PropertyInfo property) =>
            property.GetIndexParameters().Length == 0
            && !IsNavigationType(property.PropertyType)
            && (property.IsDefined(typeof(ColumnAttribute), inherit: true) || IsScalarType(property.PropertyType));

        /// <summary>
        /// True if a property is a COLUMN of the entity's table - one that is
        /// written by INSERT and UPDATE, tracked for changes and
        /// concurrency-checked. Columns are found the way EF finds them:
        ///
        ///  - a property of a scalar type (see <see cref="IsScalarType"/>) is
        ///    a column;
        ///  - a property of any other type is not, unless it is marked
        ///    [Column], which states outright that it is one;
        ///  - [NotMapped] always takes a property out;
        ///  - a navigation is never a column.
        ///
        /// So a collection, a dictionary, or a helper object on an entity is
        /// simply left alone instead of being sent to the database.
        /// </summary>
        /// <param name="property">The property to test.</param>
        internal static bool IsColumnProperty(PropertyInfo property) =>
            IsLoadableProperty(property)
            && !property.IsDefined(typeof(NotMappedAttribute), inherit: true);

        /// <summary>
        /// True if a value can be written to a property: it has a setter, or
        /// it is marked [Column] or [Storage] and the field it stores its
        /// value in is known. So a property without a setter is a column only
        /// when it says so, as with LINQ to SQL's [Column(Storage = ...)].
        /// </summary>
        /// <param name="property">The property to test.</param>
        internal static bool CanWriteColumn(PropertyInfo property) =>
            property.CanWrite ||
            ((property.IsDefined(typeof(ColumnAttribute), inherit: true) || property.IsDefined(typeof(StorageAttribute), inherit: true))
             && GetStorageField(property) is not null);

        private static readonly ConcurrentDictionary<PropertyInfo, FieldInfo?> StorageFields = new();

        /// <summary>
        /// The field a column property stores its value in, which Serios
        /// writes instead of calling the setter: the field [Storage] names;
        /// otherwise the compiler's field behind an auto-property; otherwise a
        /// field of the property's type named like it with a leading
        /// underscore (<c>_name</c> or <c>_Name</c> for <c>Name</c>). Null if
        /// there is none.
        /// </summary>
        /// <param name="property">The property.</param>
        /// <exception cref="InvalidOperationException">[Storage] names a field that does not exist.</exception>
        internal static FieldInfo? GetStorageField(PropertyInfo property) =>
            StorageFields.GetOrAdd(property, FindStorageField);

        /// <summary>Finds the field <see cref="GetStorageField"/> returns.</summary>
        /// <param name="property">The property.</param>
        private static FieldInfo? FindStorageField(PropertyInfo property)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            var declared = property.GetCustomAttribute<StorageAttribute>(inherit: true)?.Name;
            var autoField = "<" + property.Name + ">k__BackingField";
            FieldInfo? convention = null;

            for (Type? type = property.DeclaringType; type is not null && type != typeof(object) && type != typeof(BaseEntity); type = type.BaseType)
            {
                foreach (var field in type.GetFields(flags))
                {
                    if (declared is not null)
                    {
                        if (field.Name == declared)
                            return field;
                        continue;
                    }

                    if (field.Name == autoField)
                        return field;

                    if (convention is null && field.FieldType == property.PropertyType && field.Name.Length > 1 && field.Name[0] == '_' &&
                        string.Equals(field.Name.TrimStart('_'), property.Name, StringComparison.OrdinalIgnoreCase))
                        convention = field;
                }
            }

            if (declared is not null)
                throw new InvalidOperationException(
                    $"{property.DeclaringType?.Name}.{property.Name} is marked [Storage(\"{declared}\")], but there is no field of that name.");

            return convention;
        }

        /// <summary>
        /// Writes a value to a column property the way LINQ to SQL does: into
        /// its storage field when one is known (see <see cref="GetStorageField"/>),
        /// so the setter's logic does not run; through the setter otherwise.
        /// The value must already be of the property's type (or null).
        /// </summary>
        /// <param name="target">The entity.</param>
        /// <param name="property">The column property.</param>
        /// <param name="value">The value.</param>
        /// <exception cref="InvalidOperationException">The property has no setter and no storage field.</exception>
        internal static void WriteColumn(object target, PropertyInfo property, object? value)
        {
            var field = GetStorageField(property);
            if (field is not null)
            {
                field.SetValue(target, field.FieldType == property.PropertyType ? value : ValueConverter.ConvertValue(value, field.FieldType));
                return;
            }

            if (!property.CanWrite)
                throw new InvalidOperationException(
                    $"{property.DeclaringType?.Name}.{property.Name} has no setter and no storage field, so a value cannot be written to it.");

            property.SetValue(target, value);
        }

        /// <summary>
        /// True if the property is the entity's version member: marked
        /// [Timestamp]. Normally a rowversion column, but any column the
        /// database changes on every write will do. An entity with a version
        /// member is concurrency-checked on its key and version alone.
        /// </summary>
        internal static bool IsVersion(PropertyInfo property) =>
            property.IsDefined(typeof(TimestampAttribute), inherit: true);

        /// <summary>
        /// True if a NON-key property holds a value the database generates,
        /// so it is never written by an INSERT or UPDATE and is read back
        /// instead: a [Timestamp] version member, or a column marked
        /// [DatabaseGenerated(Identity)] or [DatabaseGenerated(Computed)]
        /// (a computed column, a default the database fills in, a column
        /// maintained by a trigger). Key properties are handled separately -
        /// see <see cref="IsDatabaseGenerated"/>.
        /// </summary>
        internal static bool IsGeneratedColumn(PropertyInfo property)
        {
            if (IsVersion(property)) return true;

            var option = property.GetCustomAttribute<DatabaseGeneratedAttribute>()?.DatabaseGeneratedOption;
            return option == DatabaseGeneratedOption.Identity || option == DatabaseGeneratedOption.Computed;
        }

        /// <summary>
        /// True if a generated column's value can change when the row is
        /// UPDATEd, so it has to be read back after an update as well as
        /// after an insert: a [Timestamp] version member, or a column marked
        /// [DatabaseGenerated(Computed)]. An Identity column is generated
        /// once, on insert.
        /// </summary>
        internal static bool IsGeneratedOnUpdate(PropertyInfo property) =>
            IsVersion(property) ||
            property.GetCustomAttribute<DatabaseGeneratedAttribute>()?.DatabaseGeneratedOption == DatabaseGeneratedOption.Computed;

        /// <summary>
        /// When a column takes part in optimistic-concurrency checking:
        /// whatever [UpdateCheck] says, and <see cref="UpdateCheck.Always"/>
        /// when the property has no such attribute - the LINQ to SQL default.
        /// [ConcurrencyCheck] also means Always, so it changes nothing unless
        /// it is there to document the intent.
        /// </summary>
        internal static UpdateCheck GetUpdateCheck(PropertyInfo property) =>
            property.GetCustomAttribute<UpdateCheckAttribute>()?.UpdateCheck ?? UpdateCheck.Always;

        private static readonly ConcurrentDictionary<PropertyInfo, DbType?> DbTypes = new();

        /// <summary>
        /// The parameter type to use for a column's values, taken from
        /// [Column(TypeName = "...")], or null to let the provider infer it
        /// from the value. Only the SQL Server types where the inferred type
        /// can be wrong are recognised: the date/time types (a .NET DateTime
        /// compared with a column of a different date/time type may not
        /// compare equal even when they hold the same instant) and the
        /// non-Unicode string types. Any length or precision in the type name
        /// is ignored.
        ///
        /// The column name given with [Column("name")] is read separately, by
        /// <see cref="GetColumnName"/>.
        /// </summary>
        internal static DbType? GetDbType(PropertyInfo property) =>
            DbTypes.GetOrAdd(property, p => ResolveDbType(p));

        /// <summary>
        /// True if a property is an enum (or a nullable one) stored in a text
        /// column - one whose [Column(TypeName = "...")] is a char, varchar,
        /// nchar, nvarchar, text or ntext type. Its value is then written as
        /// the enum member's name, as LINQ to SQL does, and read back from it;
        /// otherwise an enum is stored as its underlying number.
        /// </summary>
        /// <param name="property">The property.</param>
        internal static bool IsEnumStoredAsString(PropertyInfo property)
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            return type.IsEnum && GetDbType(property) is DbType.String or DbType.AnsiString or DbType.StringFixedLength or DbType.AnsiStringFixedLength;
        }

        private static DbType? ResolveDbType(PropertyInfo property)
        {
            var typeName = property.GetCustomAttribute<ColumnAttribute>()?.TypeName;
            if (typeName is null || typeName.Trim().Length == 0)
                return null;

            var name = typeName.Trim();
            int parenthesis = name.IndexOf('(');
            if (parenthesis >= 0)
                name = name.Substring(0, parenthesis).Trim();

            switch (name.ToLowerInvariant())
            {
                case "datetime":
                case "smalldatetime":
                    return DbType.DateTime;

                case "datetime2":
                    return DbType.DateTime2;

                case "date":
                    return DbType.Date;

                case "time":
                    return DbType.Time;

                case "datetimeoffset":
                    return DbType.DateTimeOffset;

                case "varchar":
                case "char":
                case "text":
                    return DbType.AnsiString;

                case "nvarchar":
                case "nchar":
                case "ntext":
                    return DbType.String;

                default:
                    return null;
            }
        }

        /// <summary>
        /// Decides whether a single-column key is generated by the database
        /// (an IDENTITY column), i.e. left out of the INSERT and read back
        /// afterward.
        ///
        /// An explicit [DatabaseGenerated] always wins: Identity and Computed
        /// mean generated, None means you supply the value. With no
        /// [DatabaseGenerated], the same convention EF uses applies - an
        /// integral key (byte, short, int, long, decimal) is assumed to be an
        /// identity, anything else (Guid, string, ...) is assumed to be
        /// supplied by you.
        /// </summary>
        internal static bool IsDatabaseGenerated(PropertyInfo keyProperty)
        {
            var option = keyProperty.GetCustomAttribute<DatabaseGeneratedAttribute>()?.DatabaseGeneratedOption;
            if (option is not null)
                return option != DatabaseGeneratedOption.None;

            var type = Nullable.GetUnderlyingType(keyProperty.PropertyType) ?? keyProperty.PropertyType;
            return type == typeof(int) || type == typeof(long) || type == typeof(short)
                || type == typeof(byte) || type == typeof(decimal);
        }
    }
}
