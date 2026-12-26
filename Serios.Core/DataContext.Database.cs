using System.ComponentModel.DataAnnotations.Schema;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.Data.SqlClient;
using Serios.Core.Mapping;

namespace Serios.Core
{
    /// <summary>
    /// Creating and deleting the database a context's connection names, as
    /// LINQ to SQL's CreateDatabase, DeleteDatabase and DatabaseExists do.
    /// </summary>
    public partial class DataContext
    {
        /// <summary>
        /// True if the database the connection names (its Initial Catalog, or
        /// AttachDbFilename) exists on the server. Mirrors LINQ to SQL's
        /// DatabaseExists. Runs on a separate connection to the server's master
        /// database (see <see cref="CreateServerConnection"/>).
        /// </summary>
        /// <exception cref="InvalidOperationException">The connection names no database.</exception>
        /// <exception cref="NotSupportedException">The connection is not a SQL Server connection, and <see cref="CreateServerConnection"/> is not overridden.</exception>
        public bool DatabaseExists()
        {
            ThrowIfDisposed();

            var (name, _) = DatabaseTarget();
            var value = RunOnServer("SELECT CASE WHEN DB_ID(@name) IS NULL THEN 0 ELSE 1 END", name, scalar: true);

            return value is not null && value is not DBNull && Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1;
        }

        /// <summary>
        /// Creates the database the connection names, with a table for each
        /// table of <see cref="Mapping"/>, as LINQ to SQL's CreateDatabase does.
        /// The tables are the ones the context declares as
        /// <see cref="EntityTable{T}"/> or <see cref="ITable{TEntity}"/> fields
        /// and properties, and those their associations lead to; each gets its
        /// columns, its primary key and its foreign keys. See
        /// <see cref="GetCreateDatabaseScript"/> for the statements.
        ///
        /// The database is created with <c>CREATE DATABASE</c> on a separate
        /// connection to master (see <see cref="CreateServerConnection"/>);
        /// with AttachDbFilename, its data file is created at that path. The
        /// tables are then created on the context's own connection.
        /// </summary>
        /// <exception cref="InvalidOperationException">The connection names no database, or a transaction is in progress.</exception>
        /// <exception cref="NotSupportedException">The connection is not a SQL Server connection, and <see cref="CreateServerConnection"/> is not overridden.</exception>
        public void CreateDatabase()
        {
            ThrowIfDisposed();
            ThrowIfInTransaction("created");

            var (name, file) = DatabaseTarget();

            // Built first, so a mapping error is reported before anything is created.
            var script = GetCreateDatabaseScript();

            var create = "CREATE DATABASE " + EntityMapping.QuoteIdentifier(name);
            if (file is not null)
            {
                var logicalName = Path.GetFileNameWithoutExtension(file);
                create += " ON PRIMARY (NAME = N'" + logicalName.Replace("'", "''") + "', FILENAME = N'" + file.Replace("'", "''") + "')";
            }

            RunOnServer(create, null, scalar: false);

            using (UseConnection())
            {
                foreach (var statement in script)
                {
                    using var cmd = CreateCommand();
                    cmd.CommandText = statement;
                    cmd.CommandType = CommandType.Text;

                    LogCommand(cmd);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Deletes the database the connection names, with <c>DROP DATABASE</c>
        /// on a separate connection to master, as LINQ to SQL's DeleteDatabase
        /// does. The context's own connection is closed first (and, for SQL
        /// Server, its pooled connections released), since a database in use
        /// cannot be dropped. Another open connection to it still prevents the
        /// drop.
        /// </summary>
        /// <exception cref="InvalidOperationException">The connection names no database, or a transaction is in progress.</exception>
        /// <exception cref="NotSupportedException">The connection is not a SQL Server connection, and <see cref="CreateServerConnection"/> is not overridden.</exception>
        public void DeleteDatabase()
        {
            ThrowIfDisposed();
            ThrowIfInTransaction("deleted");

            var (name, _) = DatabaseTarget();

            if (_conn.State != ConnectionState.Closed)
                _conn.Close();

            _autoClose = false;
            _enlistedIn = null;

            if (_conn is SqlConnection sqlConnection)
                SqlConnection.ClearPool(sqlConnection);

            RunOnServer("DROP DATABASE " + EntityMapping.QuoteIdentifier(name), null, scalar: false);
        }

        /// <summary>
        /// Creates a connection to the server's master database, on which
        /// <see cref="CreateDatabase"/>, <see cref="DeleteDatabase"/> and
        /// <see cref="DatabaseExists"/> run their database-level statements.
        /// The default copies the context's SQL Server connection string with
        /// Initial Catalog set to master, AttachDbFilename removed, and pooling
        /// and enlistment in an ambient transaction turned off. Override it
        /// for another kind of connection. The connection is returned closed
        /// and is disposed after use.
        ///
        /// A SQL Server connection that has been opened no longer reports its
        /// password (unless the connection string has Persist Security
        /// Info=True), so with SQL Server authentication call these methods
        /// before the context first uses its connection.
        /// </summary>
        /// <exception cref="NotSupportedException">The context's connection is not a SQL Server connection.</exception>
        protected virtual IDbConnection CreateServerConnection()
        {
            if (_conn is not SqlConnection)
                throw new NotSupportedException(
                    $"CreateDatabase, DeleteDatabase and DatabaseExists need a SQL Server connection, or an override of CreateServerConnection for a {_conn.GetType().Name}.");

            var builder = new SqlConnectionStringBuilder(_conn.ConnectionString)
            {
                InitialCatalog = "master",
                AttachDBFilename = "",
                Pooling = false,
                Enlist = false,
            };

            return new SqlConnection(builder.ConnectionString);
        }

        /// <summary>
        /// The statements <see cref="CreateDatabase"/> runs, in order, once the
        /// database exists: a <c>CREATE SCHEMA</c> for each schema other than
        /// dbo, a <c>CREATE TABLE</c> for each table of <see cref="Mapping"/>,
        /// a <c>UNIQUE</c> constraint for the columns an [OtherKey] foreign key
        /// refers to, then an <c>ALTER TABLE ... ADD CONSTRAINT ... FOREIGN KEY</c>
        /// for each [ForeignKey] navigation property. Useful to review the schema,
        /// or to run it yourself on an existing database.
        ///
        /// A table holds a column for each mapped property of its entity type
        /// - for an inheritance hierarchy, of every class in it, those of
        /// derived classes allowing NULL. The SQL type is
        /// [Column(TypeName = "...")] when given, otherwise one chosen from the
        /// property's type (see <see cref="MetaDataMember.DbType"/>). A
        /// generated integer key is an IDENTITY(1,1) column; a [Timestamp]
        /// byte[] is a ROWVERSION. A column the database computes
        /// ([DatabaseGenerated(Computed)]) is created as an ordinary column:
        /// its expression is not part of the mapping.
        /// </summary>
        public IReadOnlyList<string> GetCreateDatabaseScript()
        {
            ThrowIfDisposed();

            var tables = Mapping.GetTables().ToList();
            var statements = new List<string>();

            // Schemas other than dbo, which every database already has.
            var schemas = tables
                .Select(t => TableNameParts(t.RowType.Type).Schema)
                .Where(s => s is not null && !string.Equals(s, "dbo", StringComparison.OrdinalIgnoreCase))
                .Select(s => s!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var schema in schemas)
                statements.Add("IF SCHEMA_ID(N'" + schema.Replace("'", "''") + "') IS NULL EXEC(N'CREATE SCHEMA " +
                               EntityMapping.QuoteIdentifier(schema).Replace("'", "''") + "')");

            foreach (var table in tables)
                statements.Add(CreateTableSql(table));

            // A foreign key that refers to columns other than the primary key ([OtherKey]) needs them unique.
            var uniqueKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in tables)
            {
                foreach (var type in table.RowType.InheritanceTypes)
                {
                    foreach (var association in type.Associations)
                    {
                        if (!association.IsForeignKey || association.IsPrimaryKeyReference || association.OtherKey.Count == 0) continue;

                        var other = association.OtherType.Table;
                        var columns = association.OtherKey.Select(k => k.MappedName).ToList();
                        var name = "UQ_" + TableNameParts(other.RowType.Type).Name + "_" + string.Join("_", columns);

                        if (uniqueKeys.Add(name))
                            statements.Add("ALTER TABLE " + other.TableName + " ADD CONSTRAINT " + EntityMapping.QuoteIdentifier(name) +
                                           " UNIQUE (" + string.Join(", ", columns.Select(EntityMapping.QuoteIdentifier)) + ")");
                    }
                }
            }

            foreach (var table in tables)
                statements.AddRange(ForeignKeySql(table));

            return statements;
        }

        /// <summary>The CREATE TABLE statement of one table: its columns and primary key.</summary>
        /// <param name="table">The table.</param>
        private static string CreateTableSql(MetaTable table)
        {
            var root = table.RowType;
            var lines = new List<string>();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var type in root.InheritanceTypes)
            {
                foreach (var member in type.DataMembers)
                {
                    if (member.IsAssociation || !columns.Add(member.MappedName))
                        continue;

                    // A column only a derived class has is NULL in the rows of the other classes.
                    bool derivedOnly = !ReferenceEquals(type, root);
                    lines.Add(ColumnSql(member, nullable: derivedOnly || member.CanBeNull));
                }
            }

            var key = root.IdentityMembers;
            if (key.Count > 0)
            {
                lines.Add("CONSTRAINT " + EntityMapping.QuoteIdentifier("PK_" + TableNameParts(root.Type).Name) +
                          " PRIMARY KEY (" + string.Join(", ", key.Select(k => EntityMapping.QuoteIdentifier(k.MappedName))) + ")");
            }

            var sql = new StringBuilder();
            sql.Append("CREATE TABLE ").Append(table.TableName).Append(" (\n    ");
            sql.Append(string.Join(",\n    ", lines));
            sql.Append("\n)");
            return sql.ToString();
        }

        /// <summary>The definition of one column in a CREATE TABLE statement.</summary>
        /// <param name="member">The column.</param>
        /// <param name="nullable">True if the column allows NULL.</param>
        private static string ColumnSql(MetaDataMember member, bool nullable)
        {
            var sql = EntityMapping.QuoteIdentifier(member.MappedName) + " " + member.DbType;

            var type = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
            bool integral = type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(decimal);

            if (member.IsPrimaryKey && member.IsDbGenerated && integral)
                sql += " IDENTITY(1,1)";

            // A key, a version and the discriminator never allow NULL.
            if (member.IsPrimaryKey || member.IsVersion || member.IsDiscriminator)
                nullable = false;

            return sql + (nullable ? " NULL" : " NOT NULL");
        }

        /// <summary>
        /// The ALTER TABLE statements that add a table's foreign keys: one for
        /// each [ForeignKey] navigation property of the classes stored in it,
        /// referencing the key of the table the navigation leads to.
        /// </summary>
        /// <param name="table">The table.</param>
        private static IEnumerable<string> ForeignKeySql(MetaTable table)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var tableName = TableNameParts(table.RowType.Type).Name;

            foreach (var type in table.RowType.InheritanceTypes)
            {
                foreach (var association in type.Associations)
                {
                    // A collection whose child type has no navigation property back: the child's
                    // table gets the foreign key, referring to this table.
                    if (association.IsMany && association.OtherMember is null && association.ThisKey.Count > 0 &&
                        seen.Add(association.ThisMember.Name))
                    {
                        var child = association.OtherType.Table;
                        var childName = TableNameParts(child.RowType.Type).Name;

                        yield return "ALTER TABLE " + child.TableName +
                                     " ADD CONSTRAINT " + EntityMapping.QuoteIdentifier("FK_" + childName + "_" + tableName + "_" + association.ThisMember.Name) +
                                     " FOREIGN KEY (" + string.Join(", ", association.OtherKey.Select(k => EntityMapping.QuoteIdentifier(k.MappedName))) + ")" +
                                     " REFERENCES " + table.TableName +
                                     " (" + string.Join(", ", association.ThisKey.Select(k => EntityMapping.QuoteIdentifier(k.MappedName))) + ")";
                        continue;
                    }

                    if (!association.IsForeignKey || association.OtherKey.Count == 0 || !seen.Add(association.ThisMember.Name))
                        continue;

                    var constraint = "FK_" + tableName + "_" + association.ThisMember.Name;

                    yield return "ALTER TABLE " + table.TableName +
                                 " ADD CONSTRAINT " + EntityMapping.QuoteIdentifier(constraint) +
                                 " FOREIGN KEY (" + string.Join(", ", association.ThisKey.Select(k => EntityMapping.QuoteIdentifier(k.MappedName))) + ")" +
                                 " REFERENCES " + association.OtherType.Table.TableName +
                                 " (" + string.Join(", ", association.OtherKey.Select(k => EntityMapping.QuoteIdentifier(k.MappedName))) + ")";
                }
            }
        }

        /// <summary>
        /// The schema (null if none is given) and bare name of an entity type's
        /// table, from [Table] or the class name.
        /// </summary>
        /// <param name="rootType">The entity type, or the root of its inheritance hierarchy.</param>
        private static (string? Schema, string Name) TableNameParts(Type rootType)
        {
            var table = rootType.GetCustomAttribute<TableAttribute>();
            if (table is null)
                return (null, rootType.Name);

            if (!string.IsNullOrEmpty(table.Schema))
                return (table.Schema, table.Name);

            // [Table("schema.name")], possibly quoted by hand.
            var parts = table.Name.Split('.').Select(p => p.Trim().TrimStart('[').TrimEnd(']')).ToArray();
            return parts.Length > 1 ? (parts[parts.Length - 2], parts[parts.Length - 1]) : (null, parts[0]);
        }

        /// <summary>
        /// The name of the database the connection names, and the data file
        /// for a SQL Server connection with AttachDbFilename (else null). A
        /// SQL Server connection with no Initial Catalog names its database by
        /// the file's path.
        /// </summary>
        /// <exception cref="InvalidOperationException">The connection names no database.</exception>
        private (string Name, string? File) DatabaseTarget()
        {
            string? name = _conn.Database;
            string? file = null;

            if (_conn is SqlConnection)
            {
                var builder = new SqlConnectionStringBuilder(_conn.ConnectionString);
                file = string.IsNullOrEmpty(builder.AttachDBFilename) ? null : builder.AttachDBFilename;
                name = string.IsNullOrEmpty(builder.InitialCatalog) ? file : builder.InitialCatalog;
            }

            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException("The connection does not name a database: give its connection string an Initial Catalog (or AttachDbFilename).");

            return (name!, file);
        }

        /// <summary>Throws if a transaction is in progress, as a database cannot be created or dropped inside one.</summary>
        /// <param name="what">"created" or "deleted", for the message.</param>
        /// <exception cref="InvalidOperationException">A transaction is in progress.</exception>
        private void ThrowIfInTransaction(string what)
        {
            if (_transaction is not null || _autoTransaction is not null)
                throw new InvalidOperationException($"A database cannot be {what} while a transaction is in progress.");
        }

        /// <summary>
        /// Runs one statement on a new connection to the server's master
        /// database (see <see cref="CreateServerConnection"/>), and disposes the
        /// connection.
        /// </summary>
        /// <param name="sql">The statement.</param>
        /// <param name="databaseName">The value of the @name parameter, or null for a statement without one.</param>
        /// <param name="scalar">True to return the first column of the first row; false to return the rows affected.</param>
        private object? RunOnServer(string sql, string? databaseName, bool scalar)
        {
            using var server = CreateServerConnection();
            server.Open();

            using var cmd = server.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandType = CommandType.Text;

            if (_commandTimeout is not null)
                cmd.CommandTimeout = _commandTimeout.Value;

            if (databaseName is not null)
                AddParameter(cmd, "@name", databaseName);

            LogCommand(cmd);
            return scalar ? cmd.ExecuteScalar() : cmd.ExecuteNonQuery();
        }
    }
}
