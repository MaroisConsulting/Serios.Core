using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// Base class for all mapped entities.
    /// Provides change tracking via snapshot comparison, as in
    /// the tracked entity pattern in LINQ-to-SQL.
    /// </summary>
    public abstract class BaseEntity
    {
        /// <summary>
        /// The DataContext that loaded (or saved) this entity, for navigation
        /// properties to load related entities through on demand (their
        /// EntityRef/EntitySet loader delegates call it). Set internally by
        /// DataContext when the entity is loaded, tracked, attached, or has been
        /// inserted. Null for an entity that hasn't been loaded from or
        /// attached to a DataContext yet (e.g. one you just "new"'d up) -
        /// navigation property getters should handle that case gracefully -
        /// and also null while the context's
        /// <see cref="Serios.Core.DataContext.DeferredLoadingEnabled"/> is
        /// false, so that nothing is loaded on demand.
        /// </summary>
        public DataContext? DataContext
        {
            get => OwningContext is { DeferredLoadingEnabled: true } context ? context : null;
            internal set => OwningContext = value;
        }

        /// <summary>
        /// The context the entity belongs to, whether or not deferred loading
        /// is enabled. Serios uses this, not <see cref="DataContext"/>, to tell
        /// a loaded entity from a new one.
        /// </summary>
        internal DataContext? OwningContext { get; private set; }

        /// <summary>Creates an entity, and calls <see cref="OnCreated"/>.</summary>
        protected BaseEntity()
        {
            OnCreated();
        }

        /// <summary>
        /// Called when the entity object is created - by your code or by a
        /// query - as LINQ to SQL's generated OnCreated partial method is.
        /// It runs from BaseEntity's constructor: after the derived class's
        /// field and property initializers, but before the body of its own
        /// constructor.
        /// </summary>
        protected virtual void OnCreated()
        {
        }

        /// <summary>
        /// Called after the entity has been loaded from a row (and, in a
        /// tracking context, tracked), as LINQ to SQL's OnLoaded partial method
        /// is. Not called when a query returns an entity the context already
        /// tracks, nor by Refresh.
        /// </summary>
        protected virtual void OnLoaded()
        {
        }

        /// <summary>
        /// Called by SubmitChanges for each entity it is about to insert,
        /// update or delete, before any statement is sent - as LINQ to SQL's
        /// OnValidate partial method is. Throw to stop the save: nothing is
        /// written. The entity may still be changed here; the change is saved.
        /// </summary>
        /// <param name="action">What SubmitChanges is about to do with the entity.</param>
        protected virtual void OnValidate(ChangeAction action)
        {
        }

        /// <summary>Calls <see cref="OnLoaded"/>.</summary>
        internal void RaiseLoaded() => OnLoaded();

        /// <summary>Calls <see cref="OnValidate"/>.</summary>
        /// <param name="action">What SubmitChanges is about to do with the entity.</param>
        internal void RaiseValidate(ChangeAction action) => OnValidate(action);

        /// <summary>
        /// Snapshot of property values at the time the entity was loaded -
        /// covers both ordinary tracked properties and concurrency tokens
        /// ([ConcurrencyCheck] / [Timestamp]; the latter aren't writable by an
        /// UPDATE, but their loaded value is still needed for the
        /// optimistic-concurrency WHERE clause check).
        /// </summary>
        private readonly Dictionary<string, object?> _snapshot = new();

        /// <summary>
        /// The key value(s) this entity had when it was last loaded or saved -
        /// the identity of its row in the database. Kept apart from the
        /// current key value(s) so that a key property changed in memory can
        /// be detected (see <see cref="GetChangedKeyPropertyName"/>) and can
        /// never redirect an UPDATE or DELETE to a different row. Empty until
        /// the first snapshot is taken.
        /// </summary>
        private readonly Dictionary<string, object?> _keySnapshot = new();

        /// <summary>
        /// True once a snapshot has been taken, i.e. the entity has been
        /// loaded or saved and <see cref="_snapshot"/> says what the database
        /// row held at that point.
        /// </summary>
        private bool _hasSnapshot;

        /// <summary>
        /// True after the entity was attached "as modified": every column then
        /// counts as changed, so the next UPDATE writes them all, until the
        /// next snapshot is taken.
        /// </summary>
        private bool _forceModified;

        private EntityMetadata Meta => EntityMetadata.For(GetType());

        /// <summary>
        /// Captures the current state of all tracked and database-generated
        /// properties, and of the key. Called after loading from DB and after
        /// a successful SubmitChanges().
        /// </summary>
        internal void TakeSnapshot()
        {
            _snapshot.Clear();
            _keySnapshot.Clear();
            _hasSnapshot = true;
            _forceModified = false;
            var meta = Meta;

            foreach (var prop in meta.EffectiveKeyProperties)
                _keySnapshot[prop.Name] = CopyForSnapshot(prop.GetValue(this));

            foreach (var prop in meta.TrackedProperties)
                _snapshot[prop.Name] = CopyForSnapshot(prop.GetValue(this));

            foreach (var prop in meta.GeneratedProperties)
                _snapshot[prop.Name] = CopyForSnapshot(prop.GetValue(this));
        }

        // A byte[] column is copied so that changing the array in place is
        // still seen as a change (the snapshot would otherwise share the array).
        private static object? CopyForSnapshot(object? value) =>
            value is byte[] bytes ? bytes.Clone() : value;

        /// <summary>
        /// Compares two column values: byte arrays by content, everything
        /// else with Equals.
        /// </summary>
        /// <param name="a">The first value.</param>
        /// <param name="b">The second value.</param>
        internal static bool ValuesEqual(object? a, object? b)
        {
            if (a is byte[] x && b is byte[] y)
                return x.SequenceEqual(y);

            return Equals(a, b);
        }

        private bool HasChanged(PropertyInfo prop) =>
            !ValuesEqual(_snapshot.TryGetValue(prop.Name, out var snapshotValue) ? snapshotValue : null,
                         prop.GetValue(this));

        /// <summary>
        /// Gets the value a column property had when the entity was last
        /// loaded or saved - what the database row holds, as far as this
        /// entity knows. Returns false if there is no snapshot value for that
        /// property (the entity was never loaded or saved, or the property is
        /// not a tracked column).
        /// </summary>
        /// <param name="propertyName">The name of the column property.</param>
        /// <param name="value">The snapshot value, when the method returns true.</param>
        internal bool TryGetOriginalValue(string propertyName, out object? value) =>
            _snapshot.TryGetValue(propertyName, out value);

        /// <summary>
        /// Returns <see langword="true"/> if any property has changed
        /// since the last snapshot.
        /// </summary>
        internal bool IsDirty
        {
            get
            {
                if (_forceModified && Meta.TrackedProperties.Count > 0)
                    return true;

                foreach (var prop in Meta.TrackedProperties)
                {
                    if (HasChanged(prop))
                        return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Returns the names of all properties that have changed since the last snapshot.
        /// Used by <c>DataContext.ExecuteUpdate()</c> to build the SET clause —
        /// only changed columns are updated.
        /// </summary>
        internal IEnumerable<string> GetChangedProperties() =>
            Meta.TrackedProperties
                .Where(prop => _forceModified || HasChanged(prop))
                .Select(prop => prop.Name);

        /// <summary>
        /// The columns whose values differ from the snapshot, each with its
        /// current and snapshot value: a changed key column first, then each
        /// changed ordinary column (every one of them after an attach "as
        /// modified"). Empty if no snapshot has been taken.
        /// </summary>
        internal List<ModifiedMemberInfo> GetModifiedMembers()
        {
            var result = new List<ModifiedMemberInfo>();
            if (!_hasSnapshot)
                return result;

            var meta = Meta;

            foreach (var prop in meta.EffectiveKeyProperties)
            {
                var current = prop.GetValue(this);
                if (_keySnapshot.TryGetValue(prop.Name, out var original) && !ValuesEqual(original, current))
                    result.Add(new ModifiedMemberInfo(prop, current, CopyForSnapshot(original)));
            }

            foreach (var prop in meta.TrackedProperties)
            {
                var current = prop.GetValue(this);
                var original = GetSnapshotValue(prop);
                if (_forceModified || !ValuesEqual(original, current))
                    result.Add(new ModifiedMemberInfo(prop, current, CopyForSnapshot(original)));
            }

            return result;
        }

        /// <summary>
        /// A new instance of the entity's class holding its snapshot values -
        /// the key, the ordinary columns and the writable generated columns -
        /// or, with no snapshot, its current values. Navigation properties are
        /// left as the new instance's constructor sets them. The copy belongs
        /// to no context.
        /// </summary>
        internal BaseEntity CreateOriginalCopy()
        {
            var copy = (BaseEntity)Activator.CreateInstance(GetType(), nonPublic: true)!;
            var meta = Meta;

            foreach (var prop in meta.EffectiveKeyProperties)
            {
                if (EntityMapping.CanWriteColumn(prop))
                    EntityMapping.WriteColumn(copy, prop, CopyForSnapshot(_keySnapshot.TryGetValue(prop.Name, out var original) ? original : prop.GetValue(this)));
            }

            foreach (var prop in meta.TrackedProperties.Concat(meta.GeneratedProperties))
            {
                if (EntityMapping.CanWriteColumn(prop))
                    EntityMapping.WriteColumn(copy, prop, CopyForSnapshot(_hasSnapshot && _snapshot.TryGetValue(prop.Name, out var original) ? original : prop.GetValue(this)));
            }

            return copy;
        }

        /// <summary>
        /// Makes every column count as changed until the next snapshot, so the
        /// next UPDATE writes them all. Used by DataContext.Attach(entity,
        /// asModified: true), for an entity whose original values are not
        /// known.
        /// </summary>
        internal void MarkAllModified() => _forceModified = true;

        /// <summary>
        /// Takes the snapshot from ANOTHER instance of the same type that holds
        /// the original values, instead of from this one: the entity then
        /// counts as changed wherever it differs from <paramref name="original"/>,
        /// and an UPDATE is checked against the original's values. Used by
        /// DataContext.Attach(entity, original).
        /// </summary>
        /// <param name="original">An instance holding the values the row had when this entity was read.</param>
        internal void TakeSnapshotFrom(BaseEntity original)
        {
            TakeSnapshot();

            var meta = Meta;

            foreach (var prop in meta.EffectiveKeyProperties)
                _keySnapshot[prop.Name] = CopyForSnapshot(prop.GetValue(original));

            foreach (var prop in meta.TrackedProperties)
                _snapshot[prop.Name] = CopyForSnapshot(prop.GetValue(original));

            foreach (var prop in meta.GeneratedProperties)
                _snapshot[prop.Name] = CopyForSnapshot(prop.GetValue(original));
        }

        /// <summary>
        /// Returns every property marked with <see cref="KeyAttribute"/> -
        /// one for a normal single-column key, more than one for a composite
        /// key, none at all for an entity generated or hand-written without
        /// [Key].
        /// </summary>
        internal IReadOnlyList<PropertyInfo> GetPrimaryKeyProperties() => Meta.KeyProperties;

        /// <summary>
        /// Returns the ordinary column properties - every public readable,
        /// writable instance property of a scalar type (or marked [Column])
        /// except <see cref="DataContext"/> (framework plumbing), [NotMapped]
        /// properties, navigation properties, every <see cref="KeyAttribute"/>-marked
        /// property, and every database-generated property ([Timestamp], or
        /// [DatabaseGenerated(Identity/Computed)]) — none of those are settable
        /// columns. PK columns are excluded because a PK value should never
        /// appear in an UPDATE's SET clause. Generated columns are excluded
        /// because the database supplies their value - an explicit value for
        /// a rowversion or computed column would be rejected the same way an
        /// explicit identity value is. A [ConcurrencyCheck] column is an
        /// ordinary settable column.
        ///
        /// For an entity with no [Key] property at all (generated or
        /// hand-written without it), falls back to
        /// excluding the "{TypeName}_ID" naming guess instead,
        /// so that column still isn't treated as an ordinary settable one.
        ///
        /// Worked out once per entity type and cached.
        /// </summary>
        internal IEnumerable<PropertyInfo> GetTrackedProperties() => Meta.TrackedProperties;

        /// <summary>
        /// Returns every primary key column's current value, keyed by column
        /// name - one entry for a normal single-column PK, multiple entries for
        /// a composite PK. This is what DataContext actually uses to build a
        /// WHERE clause for UPDATE/DELETE/Refresh.
        ///
        /// Falls back to the "{TypeName}_ID" naming guess if no property
        /// carries [Key] at all - keeps an entity generated or hand-written
        /// without it working unchanged (for whatever single-column,
        /// dbo-convention tables it already worked against). Throws
        /// <see cref="InvalidOperationException"/> if the entity has neither.
        /// </summary>
        internal IReadOnlyDictionary<string, object?> GetKeyValues()
        {
            var meta = Meta;

            if (meta.KeyProperties.Count > 0)
                return meta.KeyProperties.ToDictionary(p => p.Name, p => p.GetValue(this));

            var fallback = meta.FallbackKeyProperty
                ?? throw new InvalidOperationException(
                    $"{GetType().Name} has no [Key] property and no '{GetType().Name}_ID' property, so its key cannot be determined.");

            return new Dictionary<string, object?> { [fallback.Name] = fallback.GetValue(this) };
        }

        /// <summary>
        /// Returns every primary key column's ORIGINAL value - the value it
        /// had when the entity was last loaded or saved - keyed by column
        /// name. This is the identity of the entity's row in the database, so
        /// it is what a WHERE clause for UPDATE/DELETE/Refresh of a tracked
        /// entity has to use: the current value may have been changed in
        /// memory since. A key column with no snapshot yet (the entity was
        /// never loaded or saved) falls back to its current value.
        ///
        /// Throws <see cref="InvalidOperationException"/> if the entity has no
        /// key at all, exactly as <see cref="GetKeyValues"/> does.
        /// </summary>
        internal IReadOnlyDictionary<string, object?> GetOriginalKeyValues()
        {
            var keyProperties = Meta.EffectiveKeyProperties;
            if (keyProperties.Count == 0)
                return GetKeyValues();

            var result = new Dictionary<string, object?>();
            foreach (var prop in keyProperties)
                result[prop.Name] = _keySnapshot.TryGetValue(prop.Name, out var original) ? original : prop.GetValue(this);

            return result;
        }

        /// <summary>
        /// Returns the name of the first key property whose current value
        /// differs from the value it had when the entity was last loaded or
        /// saved, or null if the key is unchanged (or no snapshot has been
        /// taken yet). A changed key is never written to the database - see
        /// DataContext.SubmitChanges.
        /// </summary>
        internal string? GetChangedKeyPropertyName()
        {
            foreach (var prop in Meta.EffectiveKeyProperties)
            {
                if (_keySnapshot.TryGetValue(prop.Name, out var original) && !ValuesEqual(original, prop.GetValue(this)))
                    return prop.Name;
            }

            return null;
        }

        /// <summary>
        /// The identity-map key built from this entity's ORIGINAL key value(s)
        /// (see <see cref="GetOriginalKeyValues"/>) - the key it is registered
        /// under in the identity map, whatever its key properties hold now.
        /// Null if the entity has no determinable key.
        /// </summary>
        internal EntityKey? GetOriginalEntityKey()
        {
            var keyProperties = Meta.EffectiveKeyProperties;
            if (keyProperties.Count == 0)
                return null;

            var values = new object?[keyProperties.Count];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = _keySnapshot.TryGetValue(keyProperties[i].Name, out var original)
                    ? original
                    : keyProperties[i].GetValue(this);
            }

            return new EntityKey(Meta.IdentityType, values);
        }

        /// <summary>
        /// The identity-map key for this entity (its type plus current key
        /// value(s)), or null if the entity has no determinable key and so
        /// cannot be identified - such an entity is simply never deduplicated.
        /// </summary>
        internal EntityKey? GetEntityKey()
        {
            var keyProperties = Meta.EffectiveKeyProperties;
            if (keyProperties.Count == 0)
                return null;

            var values = new object?[keyProperties.Count];
            for (int i = 0; i < values.Length; i++)
                values[i] = keyProperties[i].GetValue(this);

            return new EntityKey(Meta.IdentityType, values);
        }

        /// <summary>
        /// Returns the columns an UPDATE or DELETE of this entity has to
        /// check, each with its LAST-LOADED (snapshot) value, for the extra
        /// WHERE conditions that detect a change made by someone else. The
        /// snapshot is used rather than the current value deliberately: the
        /// point is to verify the database still holds what THIS entity last
        /// read.
        ///
        /// Which columns, as in LINQ to SQL: if the entity has a version
        /// member ([Timestamp]), just that. Otherwise every column whose
        /// update check is Always, plus every WhenChanged column this entity
        /// has changed. Empty if no snapshot has been taken - there is then
        /// nothing to compare with.
        /// </summary>
        internal IReadOnlyList<KeyValuePair<PropertyInfo, object?>> GetUpdateCheckValues()
        {
            var result = new List<KeyValuePair<PropertyInfo, object?>>();
            if (!_hasSnapshot)
                return result;

            var meta = Meta;

            if (meta.VersionProperties.Count > 0)
            {
                foreach (var prop in meta.VersionProperties)
                    result.Add(new KeyValuePair<PropertyInfo, object?>(prop, GetSnapshotValue(prop)));

                return result;
            }

            foreach (var (prop, check) in meta.UpdateCheckedProperties)
            {
                if (check == UpdateCheck.WhenChanged && !HasChanged(prop)) continue;

                result.Add(new KeyValuePair<PropertyInfo, object?>(prop, GetSnapshotValue(prop)));
            }

            return result;
        }

        /// <summary>The snapshot value of a column property, or null if it has none.</summary>
        /// <param name="prop">The column property.</param>
        private object? GetSnapshotValue(PropertyInfo prop) =>
            _snapshot.TryGetValue(prop.Name, out var value) ? value : null;

        /// <summary>
        /// Brings the entity into line with the row now in the database, in
        /// one of the three <see cref="RefreshMode"/> ways. Whatever the mode,
        /// the snapshot becomes the database's values - so the next UPDATE or
        /// DELETE checks against the row as it is now - and database-generated
        /// columns take the database's value. The modes differ in what
        /// happens to the ordinary columns' CURRENT values:
        ///
        ///  - OverwriteCurrentValues: all replaced by the database's;
        ///  - KeepChanges: replaced unless this entity has changed them;
        ///  - KeepCurrentValues: all kept.
        ///
        /// A column missing from <paramref name="databaseValues"/> is left
        /// untouched.
        /// </summary>
        /// <param name="mode">How current values are reconciled.</param>
        /// <param name="databaseValues">The row's values, by property name, already converted to each property's type.</param>
        internal void ApplyDatabaseValues(RefreshMode mode, IReadOnlyDictionary<string, object?> databaseValues)
        {
            var meta = Meta;

            foreach (var prop in meta.TrackedProperties)
            {
                if (!databaseValues.TryGetValue(prop.Name, out var databaseValue)) continue;

                // Decided against the OLD snapshot, before it is replaced below.
                bool keepCurrent = mode == RefreshMode.KeepCurrentValues
                                || (mode == RefreshMode.KeepChanges && _hasSnapshot && HasChanged(prop));

                if (!keepCurrent)
                    EntityMapping.WriteColumn(this, prop, databaseValue);

                _snapshot[prop.Name] = CopyForSnapshot(databaseValue);
            }

            foreach (var prop in meta.GeneratedProperties)
            {
                if (!databaseValues.TryGetValue(prop.Name, out var databaseValue)) continue;

                if (EntityMapping.CanWriteColumn(prop))
                    EntityMapping.WriteColumn(this, prop, databaseValue);

                _snapshot[prop.Name] = CopyForSnapshot(databaseValue);
            }

            foreach (var prop in meta.EffectiveKeyProperties)
            {
                if (!databaseValues.TryGetValue(prop.Name, out var databaseValue)) continue;

                if (mode == RefreshMode.OverwriteCurrentValues && EntityMapping.CanWriteColumn(prop))
                    EntityMapping.WriteColumn(this, prop, databaseValue);

                _keySnapshot[prop.Name] = CopyForSnapshot(databaseValue);
            }

            _hasSnapshot = true;

            if (mode == RefreshMode.OverwriteCurrentValues)
                _forceModified = false;
        }
    }
}
