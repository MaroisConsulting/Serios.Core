using System.Data;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Serios.Core
{
    /// <summary>
    /// Batched saves: SubmitChanges sends runs of statements of one kind as a single command instead of one
    /// round trip per row.
    ///
    /// How it works: each INSERT, UPDATE or DELETE is built exactly as it is for a single row, then the
    /// statements of a run are joined into one command text, their parameters renamed so they do not clash
    /// (@Name becomes @Name_b0, @Name_b1, ...). Every statement is followed by a SELECT that returns one row:
    /// the generated key of an insert, or the number of rows the statement affected. The results are read in
    /// order, so each row's key and each conflict is still attributed to the right entity.
    ///
    /// A run ends where the next change cannot join it: a different kind of change, an entity with an
    /// InsertX/UpdateX/DeleteX override or a stored procedure, one whose columns are read back after the
    /// write (a rowversion), or an insert whose key a later insert in the run needs. Those go the one-row way.
    /// </summary>
    public partial class DataContext
    {
        /// <summary>The most parameters one batch may carry; SQL Server's limit is 2100 per command.</summary>
        private const int MaxBatchParameters = 2000;

        private static readonly Regex ParameterName = new(@"@\w+", RegexOptions.Compiled);

        private int? _batchSize;

        /// <summary>
        /// The most statements SubmitChanges sends in one command. 1 turns batching off. Unless you set it,
        /// it is <see cref="DefaultBatchSize"/>: 100 on SQL Server, 1 (off) for any other provider, because a
        /// batch needs the provider to accept several statements in one command and to return a result set
        /// for each (see <see cref="GetRowCountSql"/>).
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
        public int BatchSize
        {
            get => _batchSize ?? DefaultBatchSize;
            set
            {
                if (value < 1)
                    throw new ArgumentOutOfRangeException(nameof(value), value, "The batch size must be at least 1 (1 means no batching).");

                _batchSize = value;
            }
        }

        /// <summary>The batch size used when <see cref="BatchSize"/> has not been set: 100 for a SQL Server connection, otherwise 1.</summary>
        protected virtual int DefaultBatchSize => _conn is Microsoft.Data.SqlClient.SqlConnection ? 100 : 1;

        /// <summary>
        /// The SQL that returns the number of rows the statement before it affected. The default is SQL
        /// Server's <c>SELECT @@ROWCOUNT</c>; override it, together with <see cref="GetGeneratedKeySql"/>,
        /// for another database (<c>SELECT changes()</c> for SQLite) that is to save in batches.
        /// </summary>
        protected virtual string GetRowCountSql() => "SELECT @@ROWCOUNT";

        /// <summary>One statement of a batch, with what it returns and whom it is for.</summary>
        private sealed class BatchItem
        {
            public BatchItem(BaseEntity entity, ChangeAction action, IDbCommand command, bool returnsKey, PropertyInfo? keyProperty)
            {
                Entity = entity;
                Action = action;
                Command = command;
                ReturnsKey = returnsKey;
                KeyProperty = keyProperty;
            }

            public BaseEntity Entity { get; }
            public ChangeAction Action { get; }
            public IDbCommand Command { get; }
            public bool ReturnsKey { get; }
            public PropertyInfo? KeyProperty { get; }
        }

        /// <summary>
        /// Builds the statements of the run of changes that starts at <paramref name="start"/>, or returns null
        /// if fewer than two statements can go together (the change is then saved the ordinary way).
        /// </summary>
        /// <param name="changes">Every change of the save, in the order they must run.</param>
        /// <param name="start">Where the run starts.</param>
        /// <param name="dependents">The entities whose foreign key takes a new entity's generated key.</param>
        /// <param name="validated">The entities OnValidate has been raised for.</param>
        /// <param name="tx">The transaction the statements run in.</param>
        /// <param name="consumed">How many changes of the list the run covers (clean updates that need no statement included).</param>
        private List<BatchItem>? CollectBatch(
            List<(BaseEntity Entity, ChangeAction Action)> changes,
            int start,
            Dictionary<BaseEntity, List<KeyLink>> dependents,
            HashSet<BaseEntity> validated,
            IDbTransaction? tx,
            out int consumed)
        {
            consumed = 0;

            var action = changes[start].Action;
            var items = new List<BatchItem>();
            var waitingForKey = new HashSet<BaseEntity>(ReferenceComparer.Instance);
            int parameters = 0;
            int index = start;

            try
            {
                for (; index < changes.Count && items.Count < BatchSize; index++)
                {
                    var (entity, next) = changes[index];
                    if (next != action)
                        break;

                    // An insert that needs the key an earlier insert of this run will generate has to wait for it.
                    if (action == ChangeAction.Insert && waitingForKey.Contains(entity))
                        break;

                    var item = BuildBatchItem(entity, action, validated, tx, out bool skip);
                    if (skip)
                        continue;          // nothing to send for this entity; it is covered by the run

                    if (item is null)
                        break;

                    if (items.Count > 0 && parameters + item.Command.Parameters.Count > MaxBatchParameters)
                    {
                        item.Command.Dispose();
                        break;
                    }

                    parameters += item.Command.Parameters.Count;
                    items.Add(item);

                    if (action == ChangeAction.Insert && dependents.TryGetValue(entity, out var links))
                    {
                        foreach (var link in links)
                            waitingForKey.Add(link.Dependent);
                    }
                }
            }
            catch
            {
                foreach (var item in items)
                    item.Command.Dispose();
                throw;
            }

            if (items.Count < 2)
            {
                foreach (var item in items)
                    item.Command.Dispose();
                return null;
            }

            consumed = index - start;
            return items;
        }

        /// <summary>
        /// Builds one change's statement, or returns null if it cannot be part of a batch. <paramref name="skip"/>
        /// is true for an update that turns out to have nothing to write.
        /// </summary>
        private BatchItem? BuildBatchItem(BaseEntity entity, ChangeAction action, HashSet<BaseEntity> validated, IDbTransaction? tx, out bool skip)
        {
            skip = false;

            var type = entity.GetType();
            var meta = EntityMetadata.For(type);

            if (FindOverride(GetType(), type, action) is not null)
                return null;

            switch (action)
            {
                case ChangeAction.Insert:
                {
                    if (type.GetCustomAttribute<InsertProcedureAttribute>() is not null || meta.GeneratedProperties.Count > 0)
                        return null;

                    var command = BuildInsertCommand(entity, tx, out bool returnsKey, out var keyProperty);
                    return new BatchItem(entity, action, command, returnsKey, keyProperty);
                }

                case ChangeAction.Update:
                {
                    if (!entity.IsDirty)
                    {
                        skip = true;
                        return null;
                    }

                    if (type.GetCustomAttribute<UpdateProcedureAttribute>() is not null || meta.GeneratedOnUpdateProperties.Count > 0)
                        return null;

                    if (validated.Add(entity))
                        entity.RaiseValidate(ChangeAction.Update);

                    var changed = entity.GetChangedProperties().ToList();
                    if (changed.Count == 0)
                    {
                        skip = true;
                        return null;
                    }

                    return new BatchItem(entity, action, BuildUpdateCommand(entity, changed, tx), false, null);
                }

                default:
                {
                    if (type.GetCustomAttribute<DeleteProcedureAttribute>() is not null)
                        return null;

                    return new BatchItem(entity, action, BuildDeleteCommand(entity, tx), false, null);
                }
            }
        }

        /// <summary>
        /// Sends a run of statements as one command and applies what comes back: generated keys onto the
        /// inserted entities, and a conflict for every update or delete that matched no row.
        /// Returns how many updates and deletes were attempted.
        /// </summary>
        /// <param name="items">The statements, in order.</param>
        /// <param name="tx">The transaction the command runs in.</param>
        /// <param name="failureMode">Whether to stop at the first conflict.</param>
        /// <param name="dependents">The entities whose foreign key takes a new entity's generated key.</param>
        /// <param name="conflicts">Where the conflicts found are added.</param>
        private int ExecuteBatch(
            List<BatchItem> items,
            IDbTransaction? tx,
            ConflictMode failureMode,
            Dictionary<BaseEntity, List<KeyLink>> dependents,
            List<ObjectChangeConflict> conflicts)
        {
            try
            {
                var results = new object?[items.Count];

                using (var batch = CreateBatchCommand(items, tx))
                {
                    LogCommand(batch);

                    using var reader = batch.ExecuteReader();

                    for (int i = 0; i < items.Count; i++)
                    {
                        results[i] = reader.Read() ? reader.GetValue(0) : null;

                        if (i < items.Count - 1 && !reader.NextResult())
                            throw TooFewResults(i + 1, items.Count);
                    }
                }

                return ApplyBatchResults(items, results, i => RowExists(items[i].Entity, tx), failureMode, dependents, conflicts);
            }
            finally
            {
                foreach (var item in items)
                    item.Command.Dispose();
            }
        }

        /// <summary>The async twin of <see cref="ExecuteBatch"/>: the command and its results are awaited.</summary>
        /// <param name="items">The statements, in order.</param>
        /// <param name="tx">The transaction the command runs in.</param>
        /// <param name="failureMode">Whether to stop at the first conflict.</param>
        /// <param name="dependents">The entities whose foreign key takes a new entity's generated key.</param>
        /// <param name="conflicts">Where the conflicts found are added.</param>
        /// <param name="cancellationToken">Cancels the command.</param>
        private async Task<int> ExecuteBatchAsync(
            List<BatchItem> items,
            IDbTransaction? tx,
            ConflictMode failureMode,
            Dictionary<BaseEntity, List<KeyLink>> dependents,
            List<ObjectChangeConflict> conflicts,
            CancellationToken cancellationToken)
        {
            try
            {
                var results = new object?[items.Count];

                using (var batch = CreateBatchCommand(items, tx))
                {
                    LogCommand(batch);

                    if (batch is System.Data.Common.DbCommand dbCommand)
                    {
                        using var reader = await dbCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                        for (int i = 0; i < items.Count; i++)
                        {
                            results[i] = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? reader.GetValue(0) : null;

                            if (i < items.Count - 1 && !await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
                                throw TooFewResults(i + 1, items.Count);
                        }
                    }
                    else
                    {
                        using var reader = batch.ExecuteReader();

                        for (int i = 0; i < items.Count; i++)
                        {
                            results[i] = reader.Read() ? reader.GetValue(0) : null;

                            if (i < items.Count - 1 && !reader.NextResult())
                                throw TooFewResults(i + 1, items.Count);
                        }
                    }
                }

                // A delete that matched no row is a conflict only if the row is still there.
                var exists = new bool[items.Count];
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Action == ChangeAction.Delete && RowCount(results[i]) == 0)
                        exists[i] = await RowExistsAsync(items[i].Entity, tx, cancellationToken).ConfigureAwait(false);
                }

                return ApplyBatchResults(items, results, i => exists[i], failureMode, dependents, conflicts);
            }
            finally
            {
                foreach (var item in items)
                    item.Command.Dispose();
            }
        }

        /// <summary>Builds the one command a batch runs as. The caller disposes it.</summary>
        /// <param name="items">The statements, in order.</param>
        /// <param name="tx">The transaction the command runs in.</param>
        private IDbCommand CreateBatchCommand(List<BatchItem> items, IDbTransaction? tx)
        {
            var batch = CreateCommand();
            try
            {
                batch.Transaction = tx;
                batch.CommandType = CommandType.Text;
                batch.CommandText = BuildBatchText(batch, items);
                return batch;
            }
            catch
            {
                batch.Dispose();
                throw;
            }
        }

        /// <summary>The error for a database that returned fewer results than a batch has statements.</summary>
        /// <param name="returned">How many results came back.</param>
        /// <param name="expected">How many statements the batch has.</param>
        private static InvalidOperationException TooFewResults(int returned, int expected) =>
            new($"The database returned {returned} results for a batch of {expected} statements. " +
                "A context that saves in batches needs a provider that returns one result set per statement; set BatchSize to 1 to turn batching off.");

        /// <summary>
        /// Applies what a batch returned: generated keys onto the inserted entities, and a conflict for every
        /// update or delete that matched no row. Returns how many updates and deletes were attempted.
        /// </summary>
        /// <param name="items">The statements, in order.</param>
        /// <param name="results">The one value each statement returned.</param>
        /// <param name="rowExists">Whether the row of the delete at an index is still there.</param>
        /// <param name="failureMode">Whether to stop at the first conflict.</param>
        /// <param name="dependents">The entities whose foreign key takes a new entity's generated key.</param>
        /// <param name="conflicts">Where the conflicts found are added.</param>
        private int ApplyBatchResults(
            List<BatchItem> items,
            object?[] results,
            Func<int, bool> rowExists,
            ConflictMode failureMode,
            Dictionary<BaseEntity, List<KeyLink>> dependents,
            List<ObjectChangeConflict> conflicts)
        {
            int attempted = 0;

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];

                switch (item.Action)
                {
                    case ChangeAction.Insert:
                        ApplyGeneratedKey(item.Entity, item.KeyProperty, item.ReturnsKey ? results[i] : null);
                        SyncForeignKeysAfterInsert(item.Entity, dependents);
                        break;

                    case ChangeAction.Update:
                        attempted++;
                        if (RowCount(results[i]) == 0)
                            conflicts.Add(new ObjectChangeConflict(this, item.Entity));
                        break;

                    default:
                        attempted++;
                        if (RowCount(results[i]) == 0 && rowExists(i))
                            conflicts.Add(new ObjectChangeConflict(this, item.Entity));
                        break;
                }

                if (conflicts.Count > 0 && failureMode == ConflictMode.FailOnFirstConflict)
                    break;
            }

            return attempted;
        }

        /// <summary>
        /// Joins the statements into one command text, copying their parameters onto <paramref name="batch"/>
        /// under names that are unique within it.
        /// </summary>
        /// <param name="batch">The command the batch runs as.</param>
        /// <param name="items">The statements, in order.</param>
        private string BuildBatchText(IDbCommand batch, List<BatchItem> items)
        {
            var text = new StringBuilder();

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (IDataParameter original in item.Command.Parameters)
                {
                    var name = original.ParameterName + "_b" + i.ToString(CultureInfo.InvariantCulture);
                    renamed[original.ParameterName] = name;

                    var copy = batch.CreateParameter();
                    copy.ParameterName = name;
                    copy.Value = original.Value;
                    copy.DbType = original.DbType;
                    batch.Parameters.Add(copy);
                }

                var statement = ParameterName.Replace(item.Command.CommandText.Trim(), m => renamed.TryGetValue(m.Value, out var name) ? name : m.Value);

                text.Append(statement);
                if (!statement.EndsWith(";", StringComparison.Ordinal))
                    text.Append(';');

                // An insert that reads its key back already returns a row; every other statement is
                // followed by the count of rows it affected, so that each statement returns exactly one.
                if (!(item.Action == ChangeAction.Insert && item.ReturnsKey))
                    text.Append(' ').Append(GetRowCountSql()).Append(';');

                text.Append('\n');
            }

            return text.ToString();
        }

        /// <summary>The row count a statement's follow-up SELECT returned; a missing value counts as none.</summary>
        /// <param name="value">The value returned.</param>
        private static long RowCount(object? value) =>
            value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
