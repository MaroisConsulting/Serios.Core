using System.Data;
using System.Data.Common;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// <see cref="SubmitChangesAsync(CancellationToken)"/>: saving without holding a thread while the database works.
    ///
    /// It works out the changes with the same code as <see cref="SubmitChanges()"/> and sends the same
    /// statements (batched as <see cref="BatchSize"/> says); only the waiting differs. Some steps stay
    /// synchronous: the InsertX/UpdateX/DeleteX methods you override and the [InsertProcedure],
    /// [UpdateProcedure] and [DeleteProcedure] mappings run as they do in <see cref="SubmitChanges()"/>,
    /// and so do the OnValidate hooks of your entities. A derived context that overrides
    /// <see cref="SubmitChanges(ConflictMode)"/> is not called by the async methods.
    /// </summary>
    public partial class DataContext
    {
        /// <summary>
        /// Saves the pending changes without blocking the thread, as <see cref="SubmitChanges()"/> does: all of
        /// them, or none, and <see cref="ChangeConflictException"/> at the first row that was changed by someone else.
        /// </summary>
        /// <param name="cancellationToken">Cancels the save; what was sent is rolled back.</param>
        public Task SubmitChangesAsync(CancellationToken cancellationToken = default) =>
            SubmitChangesAsync(ConflictMode.FailOnFirstConflict, cancellationToken);

        /// <summary>
        /// Saves the pending changes without blocking the thread, as <see cref="SubmitChanges(ConflictMode)"/>
        /// does. To run it inside a TransactionScope, create the scope with
        /// <c>TransactionScopeAsyncFlowOption.Enabled</c>.
        /// </summary>
        /// <param name="failureMode">Whether to stop at the first conflict or to try every change.</param>
        /// <param name="cancellationToken">Cancels the save; what was sent is rolled back.</param>
        public async Task SubmitChangesAsync(ConflictMode failureMode, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Read before the first await, where it is certain to be the caller's.
            var ambient = System.Transactions.Transaction.Current;

            var state = PrepareSubmit();
            if (state is null)
                return;

            using var lease = await UseConnectionAsync(cancellationToken).ConfigureAwait(false);

            IDbTransaction? ownedTx = null;
            IDbTransaction? tx = _transaction;
            if (tx is null && ambient is null)
            {
                ownedTx = await BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                tx = ownedTx;
                _autoTransaction = ownedTx;
            }

            try
            {
                _submitTransaction = tx;
                _submitting = true;

                SyncForeignKeysFromSavedParents(_inserts);

                var orderedChanges = state.Ordered;

                for (int index = 0; index < orderedChanges.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var (entity, action) = orderedChanges[index];

                    if (BatchSize > 1 && CollectBatch(orderedChanges, index, state.Dependents, state.Validated, tx, out int consumed) is { } batch)
                    {
                        state.Attempted += await ExecuteBatchAsync(batch, tx, failureMode, state.Dependents, state.Conflicts, cancellationToken).ConfigureAwait(false);
                        index += consumed - 1;

                        if (state.Conflicts.Count > 0 && failureMode == ConflictMode.FailOnFirstConflict)
                            break;

                        continue;
                    }

                    try
                    {
                        switch (action)
                        {
                            case ChangeAction.Insert:
                                if (!RunOverride(ChangeAction.Insert, entity))
                                    await ExecuteInsertAsync(entity, tx, cancellationToken).ConfigureAwait(false);

                                SyncForeignKeysAfterInsert(entity, state.Dependents);

                                await CaptureGeneratedValuesAsync(entity, tx, state.PendingTokens, afterInsert: true, cancellationToken).ConfigureAwait(false);
                                break;

                            case ChangeAction.Update:
                                if (!entity.IsDirty)
                                    break;

                                if (state.Validated.Add(entity))
                                    entity.RaiseValidate(ChangeAction.Update);

                                state.Attempted++;

                                bool updated = RunOverride(ChangeAction.Update, entity)
                                    || await ExecuteUpdateAsync(entity, tx, cancellationToken).ConfigureAwait(false);

                                if (updated)
                                    await CaptureGeneratedValuesAsync(entity, tx, state.PendingTokens, afterInsert: false, cancellationToken).ConfigureAwait(false);
                                break;

                            case ChangeAction.Delete:
                                state.Attempted++;
                                if (!RunOverride(ChangeAction.Delete, entity))
                                    await ExecuteDeleteAsync(entity, tx, cancellationToken).ConfigureAwait(false);
                                break;
                        }
                    }
                    catch (ChangeConflictException)
                    {
                        state.Conflicts.Add(new ObjectChangeConflict(this, entity));
                    }

                    if (state.Conflicts.Count > 0 && failureMode == ConflictMode.FailOnFirstConflict)
                        break;
                }

                ThrowIfConflicts(state);

                if (ownedTx is not null)
                    await CommitAsync(ownedTx).ConfigureAwait(false);
            }
            catch
            {
                RestoreInsertState(state.OriginalState);

                if (ownedTx is not null)
                {
                    try { await RollbackAsync(ownedTx).ConfigureAwait(false); }
                    catch { /* keep the original exception, not a secondary rollback failure */ }
                }

                throw;
            }
            finally
            {
                _submitting = false;
                _submitTransaction = null;
                _autoTransaction = null;
                ownedTx?.Dispose();
            }

            FinishSubmit(state);
        }

        // ---- transaction ---------------------------------------------------------------------

        /// <summary>Starts the transaction a save runs in, without blocking where the provider can.</summary>
        /// <param name="cancellationToken">Cancels starting it.</param>
        private async Task<IDbTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
        {
#if NET8_0_OR_GREATER
            if (_conn is DbConnection dbConnection)
                return await dbConnection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
#endif
            await Task.CompletedTask.ConfigureAwait(false);
            return _conn.BeginTransaction();
        }

        /// <summary>Commits a transaction without blocking where the provider can. Never cancelled half way.</summary>
        /// <param name="transaction">The transaction.</param>
        private static async Task CommitAsync(IDbTransaction transaction)
        {
#if NET8_0_OR_GREATER
            if (transaction is DbTransaction dbTransaction)
            {
                await dbTransaction.CommitAsync().ConfigureAwait(false);
                return;
            }
#endif
            await Task.CompletedTask.ConfigureAwait(false);
            transaction.Commit();
        }

        /// <summary>Rolls a transaction back without blocking where the provider can.</summary>
        /// <param name="transaction">The transaction.</param>
        private static async Task RollbackAsync(IDbTransaction transaction)
        {
#if NET8_0_OR_GREATER
            if (transaction is DbTransaction dbTransaction)
            {
                await dbTransaction.RollbackAsync().ConfigureAwait(false);
                return;
            }
#endif
            await Task.CompletedTask.ConfigureAwait(false);
            transaction.Rollback();
        }

        // ---- statements ----------------------------------------------------------------------

        /// <summary>Runs a command that returns no rows, without blocking where the provider can.</summary>
        /// <param name="cmd">The command.</param>
        /// <param name="cancellationToken">Cancels the command.</param>
        private static async Task<int> ExecuteNonQueryAsync(IDbCommand cmd, CancellationToken cancellationToken) =>
            cmd is DbCommand dbCommand
                ? await dbCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false)
                : cmd.ExecuteNonQuery();

        /// <summary>Runs a command and returns its first value, without blocking where the provider can.</summary>
        /// <param name="cmd">The command.</param>
        /// <param name="cancellationToken">Cancels the command.</param>
        private static async Task<object?> ExecuteScalarCommandAsync(IDbCommand cmd, CancellationToken cancellationToken) =>
            cmd is DbCommand dbCommand
                ? await dbCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                : cmd.ExecuteScalar();

        /// <summary>The async twin of <see cref="ExecuteInsert"/>.</summary>
        /// <param name="entity">The entity to insert.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="cancellationToken">Cancels the statement.</param>
        private async Task ExecuteInsertAsync(BaseEntity entity, IDbTransaction? tx, CancellationToken cancellationToken)
        {
            if (entity.GetType().GetCustomAttribute<InsertProcedureAttribute>() is not null)
            {
                ExecuteInsert(entity, tx);       // a stored procedure runs as in SubmitChanges
                return;
            }

            using var cmd = BuildInsertCommand(entity, tx, out bool isSingleGeneratedKey, out var generatedKeyProp);

            LogCommand(cmd);

            if (!isSingleGeneratedKey)
            {
                await ExecuteNonQueryAsync(cmd, cancellationToken).ConfigureAwait(false);
                return;
            }

            ApplyGeneratedKey(entity, generatedKeyProp, await ExecuteScalarCommandAsync(cmd, cancellationToken).ConfigureAwait(false));
        }

        /// <summary>The async twin of <see cref="ExecuteUpdate"/>.</summary>
        /// <param name="entity">The dirty entity to update.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="cancellationToken">Cancels the statement.</param>
        private async Task<bool> ExecuteUpdateAsync(BaseEntity entity, IDbTransaction? tx, CancellationToken cancellationToken)
        {
            var changed = entity.GetChangedProperties().ToList();
            if (changed.Count == 0) return false;

            if (entity.GetType().GetCustomAttribute<UpdateProcedureAttribute>() is not null)
                return ExecuteUpdate(entity, tx);       // a stored procedure runs as in SubmitChanges

            using var cmd = BuildUpdateCommand(entity, changed, tx);

            LogCommand(cmd);
            int rowsAffected = await ExecuteNonQueryAsync(cmd, cancellationToken).ConfigureAwait(false);

            // No row matched: it has been changed, or deleted, since it was loaded.
            if (rowsAffected == 0)
                throw new ChangeConflictException();

            return true;
        }

        /// <summary>The async twin of <see cref="ExecuteDelete"/>.</summary>
        /// <param name="entity">The entity to delete.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="cancellationToken">Cancels the statement.</param>
        private async Task ExecuteDeleteAsync(BaseEntity entity, IDbTransaction? tx, CancellationToken cancellationToken)
        {
            if (entity.GetType().GetCustomAttribute<DeleteProcedureAttribute>() is not null)
            {
                ExecuteDelete(entity, tx);       // a stored procedure runs as in SubmitChanges
                return;
            }

            using var cmd = BuildDeleteCommand(entity, tx);

            LogCommand(cmd);
            int rowsAffected = await ExecuteNonQueryAsync(cmd, cancellationToken).ConfigureAwait(false);

            if (rowsAffected == 0 && await RowExistsAsync(entity, tx, cancellationToken).ConfigureAwait(false))
                throw new ChangeConflictException();
        }

        /// <summary>The async twin of <see cref="RowExists"/>.</summary>
        /// <param name="entity">The entity whose row is looked for.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        private async Task<bool> RowExistsAsync(BaseEntity entity, IDbTransaction? tx, CancellationToken cancellationToken)
        {
            using var cmd = CreateCommand();
            cmd.Transaction = tx;

            var whereClause = BuildRowWhereClause(entity, cmd);
            cmd.CommandText = $"SELECT COUNT(*) FROM {GetTableName(entity.GetType())} WHERE {whereClause}";
            cmd.CommandType = CommandType.Text;

            LogCommand(cmd);
            return ConvertScalar<long>(await ExecuteScalarCommandAsync(cmd, cancellationToken).ConfigureAwait(false)) > 0;
        }

        /// <summary>The async twin of <see cref="CaptureGeneratedValues"/>.</summary>
        /// <param name="entity">The entity that was written.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="pending">Where the values are held until the save has committed.</param>
        /// <param name="afterInsert">True after an INSERT, false after an UPDATE.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        private async Task CaptureGeneratedValuesAsync(
            BaseEntity entity,
            IDbTransaction? tx,
            List<(BaseEntity Entity, Dictionary<string, object?> Values)> pending,
            bool afterInsert,
            CancellationToken cancellationToken)
        {
            var meta = EntityMetadata.For(entity.GetType());
            var properties = afterInsert ? meta.GeneratedProperties : meta.GeneratedOnUpdateProperties;
            if (properties.Count == 0) return;

            using var cmd = CreateCommand();
            cmd.Transaction = tx;

            var whereClause = BuildRowWhereClause(entity, cmd);
            var columns = string.Join(", ", properties.Select(p => meta.Column(p)));
            cmd.CommandText = $"SELECT {columns} FROM {meta.TableName} WHERE {whereClause}";
            cmd.CommandType = CommandType.Text;

            LogCommand(cmd);

            IDataReader reader = cmd is DbCommand dbCommand
                ? await dbCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false)
                : cmd.ExecuteReader();

            using (reader)
            {
                bool found = reader is DbDataReader dbReader
                    ? await dbReader.ReadAsync(cancellationToken).ConfigureAwait(false)
                    : reader.Read();

                if (!found) return;

                var values = new Dictionary<string, object?>();
                for (int i = 0; i < properties.Count; i++)
                    values[properties[i].Name] = reader.IsDBNull(i) ? null : reader.GetValue(i);

                pending.Add((entity, values));
            }
        }
    }
}
