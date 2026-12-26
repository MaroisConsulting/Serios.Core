using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// A navigation property to a single related entity, and the field behind
    /// it: an EntityRef&lt;T&gt;, or a plain field of the navigation's own type
    /// (which is what an auto-property compiles to).
    /// </summary>
    internal abstract class NavigationReference
    {
        /// <summary>The field behind the navigation property, or null if none could be identified.</summary>
        private readonly FieldInfo? _backingField;

        /// <summary>Creates the description of a navigation property.</summary>
        /// <param name="ownerType">The entity type that declares (or inherits) the property.</param>
        /// <param name="navigation">The navigation property.</param>
        /// <param name="backingField">The field behind it, or null.</param>
        protected NavigationReference(Type ownerType, PropertyInfo navigation, FieldInfo? backingField)
        {
            OwnerType = ownerType;
            Navigation = navigation;
            _backingField = backingField;
        }

        /// <summary>The entity type that owns the navigation property.</summary>
        internal Type OwnerType { get; }

        /// <summary>The navigation property.</summary>
        internal PropertyInfo Navigation { get; }

        /// <summary>The type of the related entity.</summary>
        internal Type OtherType => Navigation.PropertyType;

        /// <summary>
        /// Returns the entity this navigation refers to if it has already
        /// been loaded or assigned in memory, WITHOUT triggering a lazy load;
        /// null if it has not (or if it refers to nothing).
        ///
        /// The value is read from the field behind the property. When no such
        /// field could be identified the only way left is the property getter
        /// itself, which may run a query - so that is done only when
        /// <paramref name="readPropertyIfNoField"/> is true. Pass true for an
        /// entity that is not attached to a DataContext (its getter has
        /// nothing to load from) and false otherwise.
        /// </summary>
        /// <param name="entity">The entity that owns the navigation property.</param>
        /// <param name="readPropertyIfNoField">Whether to fall back to the property getter.</param>
        internal BaseEntity? GetLoadedReference(BaseEntity entity, bool readPropertyIfNoField)
        {
            if (_backingField is null)
                return readPropertyIfNoField ? Navigation.GetValue(entity) as BaseEntity : null;

            var value = _backingField.GetValue(entity);

            if (value is IEntityRef reference)
                return reference.HasLoadedValue ? reference.LoadedEntity : null;

            return value as BaseEntity;
        }

        /// <summary>
        /// True if the reference already holds a loaded or assigned value -
        /// an EntityRef&lt;T&gt; marked loaded, or a plain field that is set.
        /// Never triggers a load. False when no backing field is known.
        /// </summary>
        /// <param name="entity">The entity that owns the navigation property.</param>
        internal bool HasLoadedValue(BaseEntity entity)
        {
            if (_backingField is null)
                return false;

            var value = _backingField.GetValue(entity);
            return value is IEntityRef reference ? reference.HasLoadedValue : value is not null;
        }

        /// <summary>
        /// True if the field behind the navigation property is known, so a
        /// value can be stored without running the property's setter.
        /// </summary>
        internal bool HasBackingField => _backingField is not null;

        /// <summary>
        /// Stores a value loaded on the navigation property's behalf (by load
        /// options) without running the property's setter, so no fix-up runs
        /// and no foreign key changes. Does nothing when no backing field is
        /// known: the setter could change the foreign key.
        /// </summary>
        /// <param name="entity">The entity that owns the navigation property.</param>
        /// <param name="value">The referenced entity, or null.</param>
        internal void SetLoadedValue(BaseEntity entity, BaseEntity? value)
        {
            if (_backingField is null)
                return;

            if (typeof(IEntityRef).IsAssignableFrom(_backingField.FieldType))
            {
                // EntityRef is a struct: change the boxed copy, then write it back.
                var reference = (IEntityRef)(_backingField.GetValue(entity) ?? Activator.CreateInstance(_backingField.FieldType)!);
                reference.SetLoadedEntity(value);
                _backingField.SetValue(entity, reference);
                return;
            }

            _backingField.SetValue(entity, value);
        }

        /// <summary>
        /// Gives the EntityRef behind the navigation property the source it
        /// loads from, if it has neither a value nor a source of its own.
        /// Does nothing for a navigation without an EntityRef field.
        /// </summary>
        /// <param name="entity">The entity that owns the navigation property.</param>
        /// <param name="loader">Returns the related entity, or null.</param>
        internal void TryWireLoader(BaseEntity entity, Func<BaseEntity?> loader)
        {
            if (_backingField is null || !typeof(IEntityRef).IsAssignableFrom(_backingField.FieldType))
                return;

            var reference = (IEntityRef)(_backingField.GetValue(entity) ?? Activator.CreateInstance(_backingField.FieldType)!);
            if (reference.TrySetLoader(loader))
                _backingField.SetValue(entity, reference);
        }

        /// <summary>Finds a public instance property of a type by its exact name.</summary>
        /// <param name="type">The type.</param>
        /// <param name="name">The property name.</param>
        /// <param name="what">What the property is, for the exception.</param>
        /// <exception cref="InvalidOperationException">There is no such property.</exception>
        internal static PropertyInfo RequireProperty(Type type, string name, string what) =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(p => p.Name == name)
            ?? throw new InvalidOperationException($"{type.Name} has no property '{name}' ({what}).");

        /// <summary>Splits a comma-separated list of property names.</summary>
        /// <param name="names">The list.</param>
        internal static List<string> SplitNames(string names) =>
            names.Split(',').Select(name => name.Trim()).Where(name => name.Length > 0).ToList();
    }

    /// <summary>
    /// A [ForeignKey]-decorated singular navigation property - the side of a
    /// relationship that holds the foreign key - and the scalar FK
    /// properties it keeps in sync.
    /// </summary>
    internal sealed class ForeignKeyInfo : NavigationReference
    {
        private IReadOnlyList<PropertyInfo>? _thisKey;
        private IReadOnlyList<PropertyInfo>? _otherKey;

        /// <summary>Creates the description of a foreign key navigation property.</summary>
        /// <param name="ownerType">The entity type that owns the property.</param>
        /// <param name="navigation">The navigation property.</param>
        /// <param name="scalarPropertyNames">The foreign key properties, in the order of the referenced key.</param>
        /// <param name="backingField">The field behind the property, or null.</param>
        internal ForeignKeyInfo(Type ownerType, PropertyInfo navigation, IReadOnlyList<string> scalarPropertyNames, FieldInfo? backingField)
            : base(ownerType, navigation, backingField)
        {
            ScalarPropertyNames = scalarPropertyNames;
        }

        /// <summary>
        /// The FK scalar properties, in the order of the referenced entity's
        /// key properties - one for an ordinary foreign key, several for a
        /// composite one ([ForeignKey("A,B")]).
        /// </summary>
        internal IReadOnlyList<string> ScalarPropertyNames { get; }

        /// <summary>The FK scalar properties themselves (LINQ to SQL's ThisKey).</summary>
        /// <exception cref="InvalidOperationException">A named property does not exist.</exception>
        internal IReadOnlyList<PropertyInfo> ThisKey =>
            _thisKey ??= ScalarPropertyNames
                .Select(name => RequireProperty(OwnerType, name, $"the foreign key of {OwnerType.Name}.{Navigation.Name}"))
                .ToList();

        /// <summary>True if the foreign key refers to the other entity's primary key (no [OtherKey]).</summary>
        internal bool ReferencesPrimaryKey => !Navigation.IsDefined(typeof(OtherKeyAttribute), inherit: true);

        /// <summary>
        /// The properties of the referenced entity the foreign key holds the
        /// values of (LINQ to SQL's OtherKey): those [OtherKey] names, or its
        /// key properties.
        /// </summary>
        /// <exception cref="InvalidOperationException">The two sides do not have the same number of properties.</exception>
        internal IReadOnlyList<PropertyInfo> OtherKey => _otherKey ??= ResolveOtherKey();

        /// <summary>Works out <see cref="OtherKey"/>.</summary>
        private IReadOnlyList<PropertyInfo> ResolveOtherKey()
        {
            var declared = Navigation.GetCustomAttribute<OtherKeyAttribute>(inherit: true);
            var keys = declared is null
                ? EntityMetadata.For(OtherType).EffectiveKeyProperties
                : SplitNames(declared.Names).Select(name => RequireProperty(OtherType, name, $"the [OtherKey] of {OwnerType.Name}.{Navigation.Name}")).ToList();

            if (keys.Count == 0 || keys.Count != ScalarPropertyNames.Count)
                throw new InvalidOperationException(
                    $"{OwnerType.Name}.{Navigation.Name} does not name one foreign key property for each key property of {OtherType.Name}.");

            return keys;
        }
    }

    /// <summary>
    /// A navigation property to a single related entity that holds the
    /// foreign key itself: the parent's side of a one-to-one relationship,
    /// marked [InverseProperty] with the name of the other entity's
    /// [ForeignKey] navigation property back to this one.
    /// </summary>
    internal sealed class ReverseReferenceInfo : NavigationReference
    {
        private readonly string _inverseName;
        private ForeignKeyInfo? _childForeignKey;

        /// <summary>Creates the description of a one-to-one parent-side navigation property.</summary>
        /// <param name="ownerType">The entity type that owns the property.</param>
        /// <param name="navigation">The navigation property.</param>
        /// <param name="inverseName">The name of the other entity's [ForeignKey] navigation property.</param>
        /// <param name="backingField">The field behind the property, or null.</param>
        internal ReverseReferenceInfo(Type ownerType, PropertyInfo navigation, string inverseName, FieldInfo? backingField)
            : base(ownerType, navigation, backingField)
        {
            _inverseName = inverseName;
        }

        /// <summary>The other entity's [ForeignKey] navigation property back to this one.</summary>
        /// <exception cref="InvalidOperationException">There is no such navigation property, or it refers to another type.</exception>
        internal ForeignKeyInfo ChildForeignKey => _childForeignKey ??= ResolveChildForeignKey();

        /// <summary>The properties of this entity the other entity's foreign key holds (the other side's OtherKey).</summary>
        internal IReadOnlyList<PropertyInfo> ThisKey => ChildForeignKey.OtherKey;

        /// <summary>The other entity's foreign key properties.</summary>
        internal IReadOnlyList<PropertyInfo> OtherKey => ChildForeignKey.ThisKey;

        /// <summary>Works out <see cref="ChildForeignKey"/>.</summary>
        private ForeignKeyInfo ResolveChildForeignKey()
        {
            var foreignKey = EntityMetadata.For(OtherType).ForeignKeys.FirstOrDefault(fk => fk.Navigation.Name == _inverseName);

            if (foreignKey is null || !(foreignKey.OtherType.IsAssignableFrom(OwnerType) || OwnerType.IsAssignableFrom(foreignKey.OtherType)))
                throw new InvalidOperationException(
                    $"{OwnerType.Name}.{Navigation.Name} is marked [InverseProperty(\"{_inverseName}\")], but {OtherType.Name} has no " +
                    $"[ForeignKey] navigation property of that name referring to {OwnerType.Name}.");

            return foreignKey;
        }
    }

    /// <summary>
    /// The relationship behind an EntitySet&lt;T&gt; collection: which
    /// properties of the child hold the foreign key, which properties of the
    /// owner they refer to, and the child's navigation property back to the
    /// owner if it has one.
    /// </summary>
    internal sealed class CollectionAssociation
    {
        /// <summary>Creates the description of a collection's relationship.</summary>
        /// <param name="childType">The type of the collection's items.</param>
        /// <param name="childKey">The child's foreign key properties.</param>
        /// <param name="ownerKey">The owner's properties they refer to, in the same order.</param>
        /// <param name="childForeignKey">The child's navigation property back to the owner, or null.</param>
        internal CollectionAssociation(Type childType, IReadOnlyList<PropertyInfo> childKey, IReadOnlyList<PropertyInfo> ownerKey, ForeignKeyInfo? childForeignKey)
        {
            ChildType = childType;
            ChildKey = childKey;
            OwnerKey = ownerKey;
            ChildForeignKey = childForeignKey;
        }

        /// <summary>The type of the collection's items.</summary>
        internal Type ChildType { get; }

        /// <summary>The child's foreign key properties (LINQ to SQL's OtherKey, seen from the owner).</summary>
        internal IReadOnlyList<PropertyInfo> ChildKey { get; }

        /// <summary>The owner's properties the foreign key refers to (LINQ to SQL's ThisKey).</summary>
        internal IReadOnlyList<PropertyInfo> OwnerKey { get; }

        /// <summary>The child's [ForeignKey] navigation property back to the owner, or null if it has none.</summary>
        internal ForeignKeyInfo? ChildForeignKey { get; }
    }

    /// <summary>
    /// An EntitySet&lt;T&gt; navigation property - the "many" side of a
    /// relationship - and the field behind it.
    /// </summary>
    internal sealed class CollectionInfo
    {
        /// <summary>The EntitySet&lt;T&gt; field behind the property, or null if none could be identified.</summary>
        private readonly FieldInfo? _backingField;

        private CollectionAssociation? _association;

        /// <summary>Creates the description of a collection property.</summary>
        /// <param name="ownerType">The entity type that owns the property.</param>
        /// <param name="property">The collection property.</param>
        /// <param name="backingField">The field behind it, or null.</param>
        internal CollectionInfo(Type ownerType, PropertyInfo property, FieldInfo? backingField)
        {
            OwnerType = ownerType;
            Property = property;
            _backingField = backingField;
        }

        /// <summary>The entity type that owns the collection.</summary>
        internal Type OwnerType { get; }

        internal PropertyInfo Property { get; }

        /// <summary>The type of the collection's items.</summary>
        internal Type ElementType => Property.PropertyType.GetGenericArguments()[0];

        /// <summary>
        /// The relationship behind the collection. With [ForeignKey("A,B")]
        /// on the collection itself, A and B are the child's foreign key
        /// properties, and the child needs no navigation property back.
        /// Otherwise it is the child's [ForeignKey] navigation property that
        /// refers to the owner's type - the only one, or the one
        /// [InverseProperty] on the collection names. The owner's side is its
        /// key, or the properties [OtherKey] names.
        /// </summary>
        /// <exception cref="InvalidOperationException">The relationship cannot be worked out.</exception>
        internal CollectionAssociation Association => _association ??= ResolveAssociation();

        /// <summary>Works out <see cref="Association"/>.</summary>
        private CollectionAssociation ResolveAssociation()
        {
            var childType = ElementType;
            var childMeta = EntityMetadata.For(childType);
            var declared = Property.GetCustomAttribute<ForeignKeyAttribute>(inherit: true);

            if (declared is null)
            {
                var foreignKey = DataContext.InverseForeignKey(EntityMetadata.For(OwnerType), this, childMeta);

                var ownerKey = Property.GetCustomAttribute<OtherKeyAttribute>(inherit: true) is { } otherKey
                    ? NavigationReference.SplitNames(otherKey.Names)
                        .Select(name => NavigationReference.RequireProperty(OwnerType, name, $"the [OtherKey] of {OwnerType.Name}.{Property.Name}"))
                        .ToList()
                    : foreignKey.OtherKey;

                if (ownerKey.Count != foreignKey.ThisKey.Count)
                    throw new InvalidOperationException(
                        $"{OwnerType.Name}.{Property.Name} does not name one key property for each foreign key property of {childType.Name}.");

                return new CollectionAssociation(childType, foreignKey.ThisKey, ownerKey, foreignKey);
            }

            var childKey = NavigationReference.SplitNames(declared.Name)
                .Select(name => NavigationReference.RequireProperty(childType, name, $"the [ForeignKey] of {OwnerType.Name}.{Property.Name}"))
                .ToList();

            var ownerProperties = Property.GetCustomAttribute<OtherKeyAttribute>(inherit: true) is { } names
                ? NavigationReference.SplitNames(names.Names)
                    .Select(name => NavigationReference.RequireProperty(OwnerType, name, $"the [OtherKey] of {OwnerType.Name}.{Property.Name}"))
                    .ToList()
                : EntityMetadata.For(OwnerType).EffectiveKeyProperties;

            if (ownerProperties.Count == 0 || ownerProperties.Count != childKey.Count)
                throw new InvalidOperationException(
                    $"{OwnerType.Name}.{Property.Name} does not name one foreign key property of {childType.Name} for each key property of {OwnerType.Name}.");

            // The child's navigation property back, if it has one over the same foreign key.
            var inverse = Property.GetCustomAttribute<InversePropertyAttribute>(inherit: true)?.Property;
            var back = childMeta.ForeignKeys.FirstOrDefault(fk =>
                (inverse is null || fk.Navigation.Name == inverse) &&
                (fk.OtherType.IsAssignableFrom(OwnerType) || OwnerType.IsAssignableFrom(fk.OtherType)) &&
                fk.ScalarPropertyNames.SequenceEqual(childKey.Select(p => p.Name)));

            return new CollectionAssociation(childType, childKey, ownerProperties, back);
        }

        /// <summary>
        /// Returns the entities currently in the collection if it has already
        /// been loaded (or was created loaded), WITHOUT triggering a lazy
        /// load; an empty sequence otherwise. Reading the field directly also
        /// avoids creating the EntitySet for an entity whose collection was
        /// never touched. With no identifiable field the property getter is
        /// read instead - that returns the set object, it does not load it.
        /// </summary>
        /// <param name="entity">The entity that owns the collection property.</param>
        internal IEnumerable<BaseEntity> GetLoadedItems(BaseEntity entity)
        {
            var value = _backingField is null ? Property.GetValue(entity) : _backingField.GetValue(entity);

            return value is IEntitySet set && set.HasLoadedOrAssignedValues
                ? set.LoadedItems
                : Array.Empty<BaseEntity>();
        }

        /// <summary>
        /// Gives the entity's EntitySet the source it loads from, if it has
        /// neither contents nor a source of its own. A set the field does not
        /// hold yet is created by reading the property, which does not load it.
        /// </summary>
        /// <param name="entity">The entity that owns the collection property.</param>
        /// <param name="loader">Returns the collection's contents.</param>
        internal void TryWireLoader(BaseEntity entity, Func<IEnumerable<BaseEntity>> loader)
        {
            var value = _backingField?.GetValue(entity) ?? Property.GetValue(entity);
            if (value is IEntitySet set)
                set.TrySetDeferredSource(loader);
        }
    }

    /// <summary>
    /// Everything DataContext needs to know about an entity type, worked out by
    /// reflection ONCE per type and cached. Before this existed, every dirty
    /// check, snapshot and key lookup re-scanned the entity's properties and
    /// attributes, which made SubmitChanges cost grow with
    /// (tracked entities x properties) reflection calls.
    /// </summary>
    internal sealed class EntityMetadata
    {
        private static readonly ConcurrentDictionary<Type, EntityMetadata> Cache = new();

        internal static EntityMetadata For(Type entityType) =>
            Cache.GetOrAdd(entityType, t => new EntityMetadata(t));

        /// <summary>Property name to the quoted column name it maps to, for use in SQL.</summary>
        private readonly Dictionary<string, string> _columnSql = new();

        /// <summary>
        /// The quoted SQL name of the column a property maps to - [Column("name")]
        /// if given, otherwise the property name - ready to put in a statement.
        /// </summary>
        /// <param name="property">The column property.</param>
        internal string Column(PropertyInfo property) => Column(property.Name);

        /// <summary>
        /// The quoted SQL name of the column the named property maps to. An
        /// unknown name is quoted as it is.
        /// </summary>
        /// <param name="propertyName">The column property's name.</param>
        internal string Column(string propertyName) =>
            _columnSql.TryGetValue(propertyName, out var column) ? column : EntityMapping.QuoteIdentifier(propertyName);

        private EntityMetadata(Type entityType)
        {
            EntityType = entityType;
            // Every type in a single-table inheritance hierarchy uses the root's
            // table, and shares the root's identity: a row is one object
            // whatever type it was loaded through.
            Inheritance = InheritanceInfo.For(entityType);
            IdentityType = Inheritance?.RootType ?? entityType;
            TableName = EntityMapping.GetTableName(IdentityType);

            var all = entityType
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0)
                .ToList();

            KeyProperties = all.Where(p => EntityMapping.IsKey(p)).ToList();

            foreach (var p in all)
                _columnSql[p.Name] = EntityMapping.QuoteIdentifier(EntityMapping.GetColumnName(p));

            // Pre-[Key] fallback: a property literally named "{TypeName}_ID".
            string? fallbackName = KeyProperties.Count == 0 ? entityType.Name + "_ID" : null;
            FallbackKeyProperty = fallbackName is null
                ? null
                : all.FirstOrDefault(p => p.Name == fallbackName);

            EffectiveKeyProperties = KeyProperties.Count > 0
                ? KeyProperties
                : (FallbackKeyProperty is null
                    ? new List<PropertyInfo>()
                    : new List<PropertyInfo> { FallbackKeyProperty });

            GeneratedProperties = all
                .Where(p => p.CanRead
                         && EntityMapping.IsColumnProperty(p)
                         && !EntityMapping.IsKey(p)
                         && p.Name != fallbackName
                         && EntityMapping.IsGeneratedColumn(p))
                .ToList();

            VersionProperties = GeneratedProperties.Where(p => EntityMapping.IsVersion(p)).ToList();
            GeneratedOnUpdateProperties = GeneratedProperties.Where(p => EntityMapping.IsGeneratedOnUpdate(p)).ToList();

            // Only properties that really are columns (see
            // EntityMapping.IsColumnProperty): a scalar type, or marked [Column];
            // never [NotMapped], never a navigation.
            TrackedProperties = all
                .Where(p => p.CanRead
                         && EntityMapping.IsColumnProperty(p)
                         && EntityMapping.CanWriteColumn(p)
                         && p.Name != "DataContext"
                         && !EntityMapping.IsKey(p)
                         && !EntityMapping.IsGeneratedColumn(p)
                         && p.Name != fallbackName)
                .ToList();

            var columnNames = new HashSet<string>();
            foreach (var p in TrackedProperties) columnNames.Add(p.Name);
            foreach (var p in EffectiveKeyProperties) columnNames.Add(p.Name);
            foreach (var p in GeneratedProperties) columnNames.Add(p.Name);
            ColumnNames = columnNames;

            var updateChecked = new List<(PropertyInfo Property, UpdateCheck Check)>();
            foreach (var p in TrackedProperties.Concat(GeneratedProperties))
            {
                var check = EntityMapping.GetUpdateCheck(p);
                if (check != UpdateCheck.Never)
                    updateChecked.Add((p, check));
            }
            UpdateCheckedProperties = updateChecked;

            var foreignKeys = new List<ForeignKeyInfo>();
            foreach (var p in all)
            {
                if (!typeof(BaseEntity).IsAssignableFrom(p.PropertyType) || !p.CanRead) continue;

                var fk = p.GetCustomAttribute<ForeignKeyAttribute>();
                if (fk is null) continue;

                // A field can only be matched by type alone when this is the
                // only navigation of that type - otherwise it has to match by name.
                bool onlyOfItsType = all.Count(o => o.PropertyType == p.PropertyType) == 1;

                var backingField =
                    FindBackingField(entityType, p, typeof(EntityRef<>).MakeGenericType(p.PropertyType), onlyOfItsType)
                    ?? FindBackingField(entityType, p, p.PropertyType, onlyOfItsType);

                // A composite foreign key names its scalar properties
                // comma-separated, in the order of the referenced key.
                var scalarNames = NavigationReference.SplitNames(fk.Name);

                foreignKeys.Add(new ForeignKeyInfo(entityType, p, scalarNames, backingField));
            }
            ForeignKeys = foreignKeys;

            // The parent's side of a one-to-one relationship: a reference to
            // another entity without [ForeignKey], marked [InverseProperty]
            // with the name of that entity's navigation property back.
            var reverseReferences = new List<ReverseReferenceInfo>();
            foreach (var p in all)
            {
                if (!typeof(BaseEntity).IsAssignableFrom(p.PropertyType) || !p.CanRead) continue;
                if (p.IsDefined(typeof(ForeignKeyAttribute), inherit: true)) continue;

                var inverse = p.GetCustomAttribute<InversePropertyAttribute>();
                if (inverse is null) continue;

                bool onlyOfItsType = all.Count(o => o.PropertyType == p.PropertyType) == 1;

                var backingField =
                    FindBackingField(entityType, p, typeof(EntityRef<>).MakeGenericType(p.PropertyType), onlyOfItsType)
                    ?? FindBackingField(entityType, p, p.PropertyType, onlyOfItsType);

                reverseReferences.Add(new ReverseReferenceInfo(entityType, p, inverse.Property, backingField));
            }
            ReverseReferences = reverseReferences;

            var collections = new List<CollectionInfo>();
            foreach (var p in all)
            {
                if (!p.CanRead || !p.PropertyType.IsGenericType ||
                    p.PropertyType.GetGenericTypeDefinition() != typeof(EntitySet<>))
                    continue;

                bool onlyOfItsType = all.Count(o => o.PropertyType == p.PropertyType) == 1;
                collections.Add(new CollectionInfo(entityType, p, FindBackingField(entityType, p, p.PropertyType, onlyOfItsType)));
            }
            Collections = collections;
        }

        /// <summary>
        /// Finds the instance field a navigation property stores its value in,
        /// looking through the entity type and its base types. A field of the
        /// wanted type whose name matches the property (see
        /// <see cref="IsBackingFieldName"/>) is taken first; failing that, the
        /// one and only field of that type is taken, provided the entity has
        /// no other property of the same type it could belong to.
        /// </summary>
        /// <param name="entityType">The entity type to search.</param>
        /// <param name="property">The navigation property.</param>
        /// <param name="fieldType">The exact field type to look for.</param>
        /// <param name="onlyPropertyOfItsType">True if no other property of the entity has the navigation's type.</param>
        /// <returns>The field, or null if none can be identified with confidence.</returns>
        private static FieldInfo? FindBackingField(Type entityType, PropertyInfo property, Type fieldType, bool onlyPropertyOfItsType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            // [Storage("_field")] names the field outright.
            var declared = property.GetCustomAttribute<StorageAttribute>(inherit: true)?.Name;
            if (declared is not null)
            {
                for (Type? type = entityType; type is not null && type != typeof(object); type = type.BaseType)
                {
                    var field = type.GetField(declared, flags);
                    if (field is not null)
                        return field.FieldType == fieldType ? field : null;
                }

                return null;
            }

            FieldInfo? single = null;
            int count = 0;

            for (Type? type = entityType; type is not null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(flags))
                {
                    if (field.FieldType != fieldType) continue;

                    if (IsBackingFieldName(field.Name, property.Name))
                        return field;

                    single = field;
                    count++;
                }
            }

            return onlyPropertyOfItsType && count == 1 ? single : null;
        }

        /// <summary>
        /// True if a field name is one a property of the given name would
        /// conventionally be stored in: the compiler's own field for an
        /// auto-property, or the property name with any leading underscores
        /// removed, optionally followed by "Ref", compared ignoring case.
        /// </summary>
        /// <param name="fieldName">The field's name.</param>
        /// <param name="propertyName">The property's name.</param>
        private static bool IsBackingFieldName(string fieldName, string propertyName)
        {
            // An auto-property's field is named "<PropertyName>k__BackingField".
            if (fieldName.Length > 0 && fieldName[0] == '<')
            {
                int end = fieldName.IndexOf('>');
                return end > 1 && string.Equals(fieldName.Substring(1, end - 1), propertyName, StringComparison.Ordinal);
            }

            var bare = fieldName.TrimStart('_');

            return string.Equals(bare, propertyName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(bare, propertyName + "Ref", StringComparison.OrdinalIgnoreCase);
        }

        internal Type EntityType { get; }

        /// <summary>
        /// The single-table inheritance hierarchy the type belongs to, or null
        /// if it is not part of one.
        /// </summary>
        internal InheritanceInfo? Inheritance { get; }

        /// <summary>
        /// The type identity-map keys are made with: the hierarchy's root for
        /// a type in an inheritance hierarchy, otherwise the type itself.
        /// </summary>
        internal Type IdentityType { get; }

        /// <summary>Table name, quoted and schema-qualified when [Table] gives a schema - ready to put in a statement.</summary>
        internal string TableName { get; }

        /// <summary>Properties marked [Key], in declaration order.</summary>
        internal IReadOnlyList<PropertyInfo> KeyProperties { get; }

        /// <summary>
        /// Non-key properties whose value the database generates - [Timestamp],
        /// or [DatabaseGenerated(Identity/Computed)]. Never written by an
        /// INSERT or UPDATE; read back after an insert.
        /// </summary>
        internal IReadOnlyList<PropertyInfo> GeneratedProperties { get; }

        /// <summary>
        /// The <see cref="GeneratedProperties"/> whose value can also change
        /// on UPDATE - [Timestamp] and [DatabaseGenerated(Computed)] - and so
        /// are read back after an update too.
        /// </summary>
        internal IReadOnlyList<PropertyInfo> GeneratedOnUpdateProperties { get; }

        /// <summary>
        /// The [Timestamp] properties: the entity's version member(s). When
        /// there is one, an UPDATE or DELETE is checked against the key and
        /// the version only, and <see cref="UpdateCheckedProperties"/> is not
        /// consulted.
        /// </summary>
        internal IReadOnlyList<PropertyInfo> VersionProperties { get; }

        /// <summary>
        /// The non-key column properties that take part in optimistic
        /// concurrency checking on an entity WITHOUT a version member, each
        /// with its setting (Always or WhenChanged; a Never column is not
        /// listed).
        /// </summary>
        internal IReadOnlyList<(PropertyInfo Property, UpdateCheck Check)> UpdateCheckedProperties { get; }

        /// <summary>The "{TypeName}_ID" property used when there is no [Key] at all (may be null).</summary>
        internal PropertyInfo? FallbackKeyProperty { get; }

        /// <summary>
        /// The [Key] properties, or the single fallback key property if there
        /// is no [Key]; empty if neither exists (such an entity cannot be
        /// identified, so it is never put in the identity map).
        /// </summary>
        internal IReadOnlyList<PropertyInfo> EffectiveKeyProperties { get; }

        /// <summary>
        /// Ordinary column properties - the readable, writable properties of a
        /// scalar type (or marked [Column]) that are not [NotMapped], not a
        /// key and not database-generated.
        /// </summary>
        internal IReadOnlyList<PropertyInfo> TrackedProperties { get; }

        /// <summary>Names of every property that maps to a column (used by the expression translator).</summary>
        internal HashSet<string> ColumnNames { get; }

        /// <summary>[ForeignKey]-decorated singular navigation properties.</summary>
        internal IReadOnlyList<ForeignKeyInfo> ForeignKeys { get; }

        /// <summary>EntitySet&lt;T&gt; navigation properties (the "many" side of a relationship).</summary>
        internal IReadOnlyList<CollectionInfo> Collections { get; }

        /// <summary>
        /// One-to-one navigation properties on the side that does not hold the
        /// foreign key: marked [InverseProperty], without [ForeignKey].
        /// </summary>
        internal IReadOnlyList<ReverseReferenceInfo> ReverseReferences { get; }
    }
}
