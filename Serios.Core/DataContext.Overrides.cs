using System.Collections.Concurrent;
using System.Data;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Serios.Core
{
    /// <summary>
    /// Custom insert, update and delete logic for an entity type, as LINQ to
    /// SQL's InsertX / UpdateX / DeleteX partial methods provide.
    /// </summary>
    public partial class DataContext
    {
        private static readonly ConcurrentDictionary<(Type Context, Type Entity, ChangeAction Action), MethodInfo?> OverrideCache = new();

        /// <summary>The transaction SubmitChanges is running in, for ExecuteDynamicInsert / Update / Delete.</summary>
        private IDbTransaction? _submitTransaction;

        /// <summary>True while SubmitChanges is sending statements.</summary>
        private bool _submitting;

        /// <summary>
        /// Inserts an entity the way SubmitChanges does by default - with its
        /// generated key read back, through [InsertProcedure] if the type has
        /// one. Call it from an InsertX override (see <see cref="RunOverride"/>)
        /// to add to the default rather than replace it.
        /// </summary>
        /// <param name="entity">The entity being inserted.</param>
        /// <exception cref="InvalidOperationException">Called outside SubmitChanges.</exception>
        protected void ExecuteDynamicInsert(BaseEntity entity)
        {
            RequireSubmitting(nameof(ExecuteDynamicInsert));
            ExecuteInsert(entity ?? throw new ArgumentNullException(nameof(entity)), _submitTransaction);
        }

        /// <summary>
        /// Updates an entity the way SubmitChanges does by default - its
        /// changed columns, with the optimistic concurrency check, through
        /// [UpdateProcedure] if the type has one. Call it from an UpdateX
        /// override. A conflict throws ChangeConflictException, which
        /// SubmitChanges handles as for any update.
        /// </summary>
        /// <param name="entity">The entity being updated.</param>
        /// <exception cref="InvalidOperationException">Called outside SubmitChanges.</exception>
        protected void ExecuteDynamicUpdate(BaseEntity entity)
        {
            RequireSubmitting(nameof(ExecuteDynamicUpdate));
            ExecuteUpdate(entity ?? throw new ArgumentNullException(nameof(entity)), _submitTransaction);
        }

        /// <summary>
        /// Deletes an entity the way SubmitChanges does by default - with the
        /// optimistic concurrency check, through [DeleteProcedure] if the type
        /// has one. Call it from a DeleteX override.
        /// </summary>
        /// <param name="entity">The entity being deleted.</param>
        /// <exception cref="InvalidOperationException">Called outside SubmitChanges.</exception>
        protected void ExecuteDynamicDelete(BaseEntity entity)
        {
            RequireSubmitting(nameof(ExecuteDynamicDelete));
            ExecuteDelete(entity ?? throw new ArgumentNullException(nameof(entity)), _submitTransaction);
        }

        /// <summary>Throws unless SubmitChanges is sending statements.</summary>
        /// <param name="method">The method called, for the message.</param>
        private void RequireSubmitting(string method)
        {
            ThrowIfDisposed();
            if (!_submitting)
                throw new InvalidOperationException($"{method} can only be called from an insert, update or delete override during SubmitChanges.");
        }

        /// <summary>
        /// Runs the context's own logic for writing an entity, if it has any,
        /// and returns true; otherwise returns false and SubmitChanges writes
        /// the entity itself. As in LINQ to SQL, the logic is a method of the
        /// derived context named Insert, Update or Delete followed by the
        /// entity's class name (or a base class's), taking the entity -
        /// public or not:
        /// <code>
        /// private void InsertCustomer(Customer customer)
        /// {
        ///     customer.Created = DateTime.UtcNow;
        ///     ExecuteDynamicInsert(customer);     // the default insert, or your own SQL
        /// }
        /// </code>
        /// It runs in SubmitChanges's transaction; commands it runs on this
        /// context (ExecuteCommand, ...) do too.
        /// </summary>
        /// <param name="action">Insert, Update or Delete.</param>
        /// <param name="entity">The entity.</param>
        private bool RunOverride(ChangeAction action, BaseEntity entity)
        {
            var method = FindOverride(GetType(), entity.GetType(), action);
            if (method is null)
                return false;

            try
            {
                method.Invoke(this, new object[] { entity });
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            return true;
        }

        /// <summary>
        /// The InsertX / UpdateX / DeleteX method of a context type for an
        /// entity type - for the class itself, or else the nearest base class
        /// that has one - or null.
        /// </summary>
        /// <param name="contextType">The context type.</param>
        /// <param name="entityType">The entity type.</param>
        /// <param name="action">Insert, Update or Delete.</param>
        private static MethodInfo? FindOverride(Type contextType, Type entityType, ChangeAction action) =>
            OverrideCache.GetOrAdd((contextType, entityType, action), key =>
            {
                if (key.Context == typeof(DataContext))
                    return null;

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                for (Type? type = key.Entity; type is not null && type != typeof(BaseEntity); type = type.BaseType)
                {
                    var name = key.Action + type.Name;

                    for (Type? owner = key.Context; owner is not null && owner != typeof(DataContext); owner = owner.BaseType)
                    {
                        var method = owner
                            .GetMethods(flags | BindingFlags.DeclaredOnly)
                            .FirstOrDefault(m => m.Name == name && m.ReturnType == typeof(void) &&
                                                 m.GetParameters() is { Length: 1 } parameters &&
                                                 parameters[0].ParameterType.IsAssignableFrom(key.Entity));

                        if (method is not null)
                            return method;
                    }
                }

                return null;
            });
    }
}
