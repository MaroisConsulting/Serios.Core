using System.Collections.ObjectModel;

namespace Serios.Core
{
    /// <summary>
    /// One optimistic-concurrency conflict: an entity whose UPDATE or DELETE
    /// affected no row, because the row has been changed or deleted since the
    /// entity was loaded. Shows what differs and lets the conflict be
    /// resolved. Mirrors LINQ-to-SQL's ObjectChangeConflict.
    ///
    /// The database row is read the first time it is needed (by
    /// <see cref="IsDeleted"/>, <see cref="MemberConflicts"/> or a Resolve
    /// call), not when the conflict is detected.
    /// </summary>
    public sealed class ObjectChangeConflict
    {
        private readonly DataContext _context;
        private Dictionary<string, object?>? _databaseValues;
        private bool _databaseRead;
        private ReadOnlyCollection<MemberChangeConflict>? _memberConflicts;

        /// <summary>Creates the conflict for an entity whose statement affected no row.</summary>
        /// <param name="context">The context that found the conflict.</param>
        /// <param name="entity">The entity in conflict.</param>
        internal ObjectChangeConflict(DataContext context, BaseEntity entity)
        {
            _context = context;
            Object = entity;
        }

        /// <summary>Gets the entity in conflict.</summary>
        public BaseEntity Object { get; }

        /// <summary>Gets whether the conflict has been resolved.</summary>
        public bool IsResolved { get; private set; }

        /// <summary>Gets whether the entity's row no longer exists in the database.</summary>
        public bool IsDeleted
        {
            get
            {
                EnsureDatabaseRead();
                return _databaseValues is null;
            }
        }

        /// <summary>
        /// Gets the columns whose value in the database differs from the
        /// value this entity loaded - the changes someone else made. Empty if
        /// the row no longer exists.
        /// </summary>
        public ReadOnlyCollection<MemberChangeConflict> MemberConflicts
        {
            get
            {
                if (_memberConflicts is null)
                {
                    EnsureDatabaseRead();

                    var list = new List<MemberChangeConflict>();
                    if (_databaseValues is not null)
                    {
                        var meta = EntityMetadata.For(Object.GetType());

                        foreach (var property in meta.TrackedProperties.Concat(meta.GeneratedProperties))
                        {
                            if (!_databaseValues.TryGetValue(property.Name, out var databaseValue)) continue;
                            if (!Object.TryGetOriginalValue(property.Name, out var originalValue)) continue;

                            if (!BaseEntity.ValuesEqual(originalValue, databaseValue))
                                list.Add(new MemberChangeConflict(this, property, originalValue, property.GetValue(Object), databaseValue));
                        }
                    }

                    _memberConflicts = list.AsReadOnly();
                }

                return _memberConflicts;
            }
        }

        /// <summary>
        /// Resolves the conflict keeping the entity's current values
        /// (<see cref="RefreshMode.KeepCurrentValues"/>). If the row no longer
        /// exists, the entity is simply no longer tracked.
        /// </summary>
        public void Resolve() => Resolve(RefreshMode.KeepCurrentValues, true);

        /// <summary>Resolves the conflict with the given mode.</summary>
        /// <param name="refreshMode">How the entity is reconciled with the database.</param>
        /// <exception cref="InvalidOperationException">The row no longer exists.</exception>
        public void Resolve(RefreshMode refreshMode) => Resolve(refreshMode, false);

        /// <summary>
        /// Resolves the conflict with the given mode: the entity is brought
        /// into line with the row now in the database, so that the next
        /// SubmitChanges checks against that row and can succeed.
        /// </summary>
        /// <param name="refreshMode">How the entity is reconciled with the database.</param>
        /// <param name="autoResolveDeletes">
        /// What to do if the row no longer exists: true stops tracking the
        /// entity (there is nothing left to update or delete); false throws.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// <paramref name="autoResolveDeletes"/> is false and the row no longer exists.
        /// </exception>
        public void Resolve(RefreshMode refreshMode, bool autoResolveDeletes)
        {
            if (IsDeleted)
            {
                if (!autoResolveDeletes)
                    throw new InvalidOperationException(
                        $"Unable to resolve the conflict on this {Object.GetType().Name}: its row no longer exists in the database.");

                _context.StopTracking(Object);
            }
            else
            {
                // Read the row again, so the entity ends up in line with the
                // database as it is now rather than as it was when the
                // conflict was examined. Throws if the row has gone since.
                _context.Refresh(refreshMode, Object);
            }

            IsResolved = true;
        }

        /// <summary>
        /// Called when one member conflict has been resolved on its own. Once
        /// every member conflict is resolved, the conflict as a whole is
        /// resolved, keeping the values those resolutions left on the entity.
        /// </summary>
        internal void OnMemberResolved()
        {
            if (IsResolved || _memberConflicts is null) return;

            if (_memberConflicts.All(member => member.IsResolved))
                Resolve(RefreshMode.KeepCurrentValues, false);
        }

        /// <summary>Reads the entity's row from the database, once.</summary>
        private void EnsureDatabaseRead()
        {
            if (_databaseRead) return;

            _databaseValues = _context.ReadDatabaseValues(Object);
            _databaseRead = true;
        }
    }
}
