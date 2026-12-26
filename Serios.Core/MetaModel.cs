using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using System.Reflection;

namespace Serios.Core.Mapping
{
    /// <summary>
    /// The mapping of a DataContext type - its tables, the entity types
    /// stored in them, their columns and associations, and its database
    /// functions - as LINQ to SQL's MetaModel describes it. Returned by
    /// <see cref="DataContext.Mapping"/>. It is read from the same attributes
    /// Serios maps with, once per context type, as it is used.
    ///
    /// The tables are the ones the context declares - its fields and
    /// properties of type <see cref="EntityTable{T}"/> or
    /// <see cref="ITable{TEntity}"/> - together with every table their
    /// associations lead to. <see cref="GetTable"/> and
    /// <see cref="GetMetaType"/> also answer for any other entity type.
    /// </summary>
    public sealed class MetaModel
    {
        private static readonly ConcurrentDictionary<Type, MetaModel> Cache = new();

        private readonly object _gate = new();
        private readonly Dictionary<Type, MetaType> _types = new();
        private readonly Dictionary<Type, MetaTable> _tables = new();
        private readonly List<MetaTable> _tableOrder = new();
        private readonly Dictionary<(Module Module, int Token), MetaFunction?> _functions = new();
        private List<MetaFunction>? _allFunctions;
        private bool _discovered;

        /// <summary>The model of a context type, built on first use and shared from then on.</summary>
        /// <param name="contextType">A type derived from <see cref="DataContext"/>, or DataContext itself.</param>
        internal static MetaModel For(Type contextType) => Cache.GetOrAdd(contextType, type => new MetaModel(type));

        /// <summary>Creates the model of a context type.</summary>
        /// <param name="contextType">The context type.</param>
        private MetaModel(Type contextType) => ContextType = contextType;

        /// <summary>The DataContext type the model describes.</summary>
        public Type ContextType { get; }

        /// <summary>
        /// Every table of the model: those the context declares, and those
        /// their associations lead to, parents and children alike. A table
        /// asked for with <see cref="GetTable"/> is included from then on.
        /// </summary>
        public IEnumerable<MetaTable> GetTables()
        {
            lock (_gate)
            {
                Discover();
                return _tableOrder.ToList();
            }
        }

        /// <summary>
        /// The table an entity type is stored in - for a class of an
        /// inheritance hierarchy, the root's table - or null if the type is
        /// not an entity type.
        /// </summary>
        /// <param name="rowType">The entity type.</param>
        public MetaTable? GetTable(Type rowType)
        {
            if (rowType is null) throw new ArgumentNullException(nameof(rowType));

            lock (_gate)
            {
                Discover();
                return TableCore(rowType);
            }
        }

        /// <summary>The mapping of an entity type, or null if the type is not an entity type.</summary>
        /// <param name="type">The entity type.</param>
        public MetaType? GetMetaType(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            if (!IsEntityType(type)) return null;

            lock (_gate)
            {
                if (!_types.TryGetValue(type, out var meta))
                {
                    meta = new MetaType(this, type);
                    _types[type] = meta;
                }

                return meta;
            }
        }

        /// <summary>
        /// The mapping of a database function method of the context - one
        /// marked [Function] - or null if the method is not one.
        /// </summary>
        /// <param name="method">The method.</param>
        public MetaFunction? GetFunction(MethodInfo method)
        {
            if (method is null) throw new ArgumentNullException(nameof(method));

            lock (_gate)
            {
                var key = (method.Module, method.MetadataToken);
                if (!_functions.TryGetValue(key, out var function))
                {
                    var attribute = method.GetCustomAttribute<FunctionAttribute>();
                    function = attribute is not null && method.DeclaringType is { } owner && owner.IsAssignableFrom(ContextType)
                        ? new MetaFunction(this, method, attribute)
                        : null;

                    _functions[key] = function;
                }

                return function;
            }
        }

        /// <summary>Every database function method of the context: each one marked [Function].</summary>
        public IEnumerable<MetaFunction> GetFunctions()
        {
            lock (_gate)
            {
                if (_allFunctions is null)
                {
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

                    var functions = new List<MetaFunction>();
                    for (Type? type = ContextType; type is not null && type != typeof(DataContext) && type != typeof(object); type = type.BaseType)
                    {
                        foreach (var method in type.GetMethods(flags))
                        {
                            if (GetFunction(method) is { } function)
                                functions.Add(function);
                        }
                    }

                    _allFunctions = functions;
                }

                return _allFunctions.ToList();
            }
        }

        /// <summary>True if a type is an entity type: one derived from <see cref="BaseEntity"/>.</summary>
        /// <param name="type">The type.</param>
        internal static bool IsEntityType(Type type) =>
            typeof(BaseEntity).IsAssignableFrom(type) && type != typeof(BaseEntity);

        /// <summary>
        /// The table of an entity type, added to the model if it is not in it
        /// yet; null if the type is not an entity type. Called under the lock.
        /// </summary>
        /// <param name="type">The entity type.</param>
        private MetaTable? TableCore(Type type)
        {
            if (!IsEntityType(type))
                return null;

            var root = InheritanceInfo.For(type)?.RootType ?? type;
            if (_tables.TryGetValue(root, out var table))
                return table;

            table = new MetaTable(this, root);
            _tables[root] = table;
            _tableOrder.Add(table);
            return table;
        }

        /// <summary>
        /// Adds the tables the context declares, and the tables their
        /// associations lead to, the first time the model is asked about its
        /// tables. Called under the lock.
        /// </summary>
        private void Discover()
        {
            if (_discovered)
                return;

            _discovered = true;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            var pending = new Queue<Type>();
            for (Type? type = ContextType; type is not null && type != typeof(DataContext) && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(flags))
                {
                    if (TableRowType(field.FieldType) is { } row)
                        pending.Enqueue(row);
                }

                foreach (var property in type.GetProperties(flags))
                {
                    if (TableRowType(property.PropertyType) is { } row)
                        pending.Enqueue(row);
                }
            }

            var seen = new HashSet<Type>();
            while (pending.Count > 0)
            {
                var type = pending.Dequeue();
                if (!IsEntityType(type))
                    continue;

                var root = InheritanceInfo.For(type)?.RootType ?? type;
                if (!seen.Add(root))
                    continue;

                TableCore(root);

                // The tables this one's associations lead to, through every class stored in it.
                var types = InheritanceInfo.For(root) is { } inheritance ? inheritance.AllTypes : new[] { root };
                foreach (var stored in types)
                {
                    var meta = EntityMetadata.For(stored);
                    foreach (var foreignKey in meta.ForeignKeys)
                        pending.Enqueue(foreignKey.Navigation.PropertyType);

                    foreach (var collection in meta.Collections)
                        pending.Enqueue(collection.ElementType);

                    foreach (var reverse in meta.ReverseReferences)
                        pending.Enqueue(reverse.OtherType);
                }
            }
        }

        /// <summary>The row type of an EntityTable&lt;T&gt; or ITable&lt;T&gt; member type, or null for any other type.</summary>
        /// <param name="memberType">The field or property type.</param>
        private static Type? TableRowType(Type memberType)
        {
            if (!memberType.IsGenericType)
                return null;

            var definition = memberType.GetGenericTypeDefinition();
            return definition == typeof(EntityTable<>) || definition == typeof(ITable<>)
                ? memberType.GetGenericArguments()[0]
                : null;
        }
    }

    /// <summary>
    /// A table of a <see cref="MetaModel"/>, as LINQ to SQL's MetaTable
    /// describes it: its name and the entity type of its rows (for an
    /// inheritance hierarchy, the root class).
    /// </summary>
    public sealed class MetaTable
    {
        private readonly Type _rootType;

        /// <summary>Creates the table of an entity type.</summary>
        /// <param name="model">The model.</param>
        /// <param name="rootType">The entity type, or the root of its inheritance hierarchy.</param>
        internal MetaTable(MetaModel model, Type rootType)
        {
            Model = model;
            _rootType = rootType;
        }

        /// <summary>The model the table belongs to.</summary>
        public MetaModel Model { get; }

        /// <summary>The table's name as it appears in SQL, quoted and schema-qualified when [Table] gives a schema, e.g. [dbo].[Name].</summary>
        public string TableName => EntityMetadata.For(_rootType).TableName;

        /// <summary>The entity type of the table's rows: for an inheritance hierarchy, its root class.</summary>
        public MetaType RowType => Model.GetMetaType(_rootType)!;

        /// <summary>Returns <see cref="TableName"/>.</summary>
        public override string ToString() => TableName;
    }

    /// <summary>
    /// The mapping of an entity type, as LINQ to SQL's MetaType describes it:
    /// its columns, key, version, associations and place in an inheritance
    /// hierarchy.
    /// </summary>
    public sealed class MetaType
    {
        private readonly EntityMetadata _meta;
        private IReadOnlyList<MetaDataMember>? _members;
        private IReadOnlyList<MetaAssociation>? _associations;

        /// <summary>Creates the mapping of an entity type.</summary>
        /// <param name="model">The model.</param>
        /// <param name="type">The entity type.</param>
        internal MetaType(MetaModel model, Type type)
        {
            Model = model;
            Type = type;
            _meta = EntityMetadata.For(type);
        }

        /// <summary>The model the type belongs to.</summary>
        public MetaModel Model { get; }

        /// <summary>The entity type.</summary>
        public Type Type { get; }

        /// <summary>The type's name.</summary>
        public string Name => Type.Name;

        /// <summary>The table the type is stored in.</summary>
        public MetaTable Table => Model.GetTable(Type)!;

        /// <summary>True if rows of the type can be identified, and so tracked and saved: it has a key.</summary>
        public bool IsEntity => _meta.EffectiveKeyProperties.Count > 0;

        /// <summary>True if an instance can be created for a row: the class is not abstract and has a parameterless constructor.</summary>
        public bool CanInstantiate => !Type.IsAbstract && Type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) is not null;

        /// <summary>The type's mapped members: its columns, then its associations (navigation properties).</summary>
        public IReadOnlyList<MetaDataMember> DataMembers => Members();

        /// <summary>The members stored in the database or loaded from it - in Serios, the same as <see cref="DataMembers"/>.</summary>
        public IReadOnlyList<MetaDataMember> PersistentDataMembers => Members();

        /// <summary>The key members, in key order.</summary>
        public IReadOnlyList<MetaDataMember> IdentityMembers =>
            _meta.EffectiveKeyProperties.Select(p => Members().First(m => m.Name == p.Name)).ToList();

        /// <summary>The key member the database generates (an identity column), or null.</summary>
        public MetaDataMember? DBGeneratedIdentityMember => IdentityMembers.FirstOrDefault(m => m.IsDbGenerated);

        /// <summary>The version member ([Timestamp]), or null.</summary>
        public MetaDataMember? VersionMember => Members().FirstOrDefault(m => m.IsVersion);

        /// <summary>The discriminator member of the type's inheritance hierarchy, or null.</summary>
        public MetaDataMember? Discriminator => Members().FirstOrDefault(m => m.IsDiscriminator);

        /// <summary>True if updates and deletes of the type are concurrency-checked: it has a version member or a column checked by [UpdateCheck].</summary>
        public bool HasUpdateCheck => _meta.VersionProperties.Count > 0 || _meta.UpdateCheckedProperties.Count > 0;

        /// <summary>
        /// The type's associations: one for each [ForeignKey] navigation
        /// property (the child side) and each EntitySet&lt;T&gt; (the parent
        /// side).
        /// </summary>
        /// <exception cref="InvalidOperationException">A collection's foreign key cannot be told apart from another.</exception>
        public IReadOnlyList<MetaAssociation> Associations => _associations ??= BuildAssociations();

        /// <summary>True if the type belongs to a single-table inheritance hierarchy.</summary>
        public bool HasInheritance => _meta.Inheritance is not null;

        /// <summary>The root of the type's inheritance hierarchy; the type itself if it has none.</summary>
        public MetaType InheritanceRoot => Model.GetMetaType(_meta.Inheritance?.RootType ?? Type)!;

        /// <summary>The nearest mapped class the type derives from in its hierarchy, or null for the root (or a type with no hierarchy).</summary>
        public MetaType? InheritanceBase
        {
            get
            {
                var inheritance = _meta.Inheritance;
                if (inheritance is null || Type == inheritance.RootType)
                    return null;

                var mapped = inheritance.AllTypes;
                for (Type? type = Type.BaseType; type is not null; type = type.BaseType)
                {
                    if (mapped.Contains(type))
                        return Model.GetMetaType(type);
                }

                return InheritanceRoot;
            }
        }

        /// <summary>Every class of the type's inheritance hierarchy, root first; just this type if it has none.</summary>
        public IReadOnlyList<MetaType> InheritanceTypes =>
            (_meta.Inheritance?.AllTypes ?? new[] { Type }).Select(t => Model.GetMetaType(t)!).ToList();

        /// <summary>The classes of the hierarchy whose <see cref="InheritanceBase"/> is this type.</summary>
        public IReadOnlyList<MetaType> DerivedTypes =>
            InheritanceTypes.Where(t => ReferenceEquals(t.InheritanceBase, this)).ToList();

        /// <summary>The discriminator value of the type, or null if it has none.</summary>
        public object? InheritanceCode => _meta.Inheritance?.CodeFor(Type);

        /// <summary>True if the type is the hierarchy's default: the one a row with an unknown discriminator is loaded as.</summary>
        public bool IsInheritanceDefault => _meta.Inheritance?.DefaultType == Type;

        /// <summary>The default class of the type's hierarchy, or null if it has none.</summary>
        public MetaType? InheritanceDefault => _meta.Inheritance is { } inheritance ? Model.GetMetaType(inheritance.DefaultType) : null;

        /// <summary>The mapping of a class of the type's hierarchy that is the type or derives from it, or null.</summary>
        /// <param name="type">The class.</param>
        public MetaType? GetInheritanceType(Type type) =>
            type is not null && Type.IsAssignableFrom(type) && InheritanceTypes.Any(t => t.Type == type) ? Model.GetMetaType(type) : null;

        /// <summary>The mapped member of the given property, or null if the property is not mapped.</summary>
        /// <param name="member">A property of the type.</param>
        public MetaDataMember? GetDataMember(MemberInfo member) =>
            member is null ? throw new ArgumentNullException(nameof(member)) : Members().FirstOrDefault(m => m.Name == member.Name);

        /// <summary>Returns the type's name.</summary>
        public override string ToString() => Name;

        /// <summary>The metadata Serios keeps for the type.</summary>
        internal EntityMetadata Metadata => _meta;

        /// <summary>The type's columns, then its associations, in declaration order.</summary>
        private IReadOnlyList<MetaDataMember> Members()
        {
            if (_members is not null)
                return _members;

            var columns = new List<MetaDataMember>();
            var associations = new List<MetaDataMember>();
            var names = new HashSet<string>();

            foreach (var property in Type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length != 0 || !names.Add(property.Name))
                    continue;

                if (_meta.ColumnNames.Contains(property.Name))
                    columns.Add(new MetaDataMember(this, property, isAssociation: false));
                else if (_meta.ForeignKeys.Any(f => f.Navigation.Name == property.Name) ||
                         _meta.Collections.Any(c => c.Property.Name == property.Name) ||
                         _meta.ReverseReferences.Any(r => r.Navigation.Name == property.Name))
                    associations.Add(new MetaDataMember(this, property, isAssociation: true));
            }

            var members = columns.Concat(associations).ToList();
            for (int i = 0; i < members.Count; i++)
                members[i].Ordinal = i;

            return _members = members;
        }

        /// <summary>Builds the associations of the type.</summary>
        private IReadOnlyList<MetaAssociation> BuildAssociations()
        {
            var associations = new List<MetaAssociation>();

            List<MetaDataMember> Members(MetaType owner, IEnumerable<PropertyInfo> properties) =>
                properties.Select(p => owner.GetDataMember(p) ?? throw new InvalidOperationException($"{owner.Name}.{p.Name} is not a mapped column.")).ToList();

            // The child side: a [ForeignKey] navigation property.
            foreach (var foreignKey in _meta.ForeignKeys)
            {
                var other = Model.GetMetaType(foreignKey.OtherType)!;

                // The parent's collection or one-to-one reference that is loaded through this foreign key, if it has one.
                MetaDataMember? otherMember = null;
                bool isUnique = false;
                foreach (var collection in other._meta.Collections)
                {
                    if (!collection.ElementType.IsAssignableFrom(Type))
                        continue;

                    try
                    {
                        if (ReferenceEquals(collection.Association.ChildForeignKey?.Navigation, foreignKey.Navigation))
                            otherMember = other.GetDataMember(collection.Property);
                    }
                    catch (InvalidOperationException)
                    {
                        // A collection whose foreign key is ambiguous is reported on the parent's side.
                    }
                }

                foreach (var reverse in other._meta.ReverseReferences)
                {
                    if (reverse.OtherType.IsAssignableFrom(Type) && ReferenceEquals(reverse.ChildForeignKey.Navigation, foreignKey.Navigation))
                    {
                        otherMember = other.GetDataMember(reverse.Navigation);
                        isUnique = true;
                    }
                }

                associations.Add(new MetaAssociation(
                    thisMember: GetDataMember(foreignKey.Navigation)!,
                    otherType: other,
                    otherMember: otherMember,
                    thisKey: Members(this, foreignKey.ThisKey),
                    otherKey: Members(other, foreignKey.OtherKey),
                    isForeignKey: true,
                    isMany: false,
                    isUnique: isUnique,
                    deleteOnNull: foreignKey.Navigation.IsDefined(typeof(DeleteOnNullAttribute), inherit: true)));
            }

            // The parent side: an EntitySet<T> of the rows whose foreign key holds this row's key.
            foreach (var collection in _meta.Collections)
            {
                var child = Model.GetMetaType(collection.ElementType)!;
                var association = collection.Association;

                associations.Add(new MetaAssociation(
                    thisMember: GetDataMember(collection.Property)!,
                    otherType: child,
                    otherMember: association.ChildForeignKey is { } back ? child.GetDataMember(back.Navigation) : null,
                    thisKey: Members(this, association.OwnerKey),
                    otherKey: Members(child, association.ChildKey),
                    isForeignKey: false,
                    isMany: true,
                    isUnique: false,
                    deleteOnNull: false));
            }

            // The parent side of a one-to-one relationship.
            foreach (var reverse in _meta.ReverseReferences)
            {
                var child = Model.GetMetaType(reverse.OtherType)!;

                associations.Add(new MetaAssociation(
                    thisMember: GetDataMember(reverse.Navigation)!,
                    otherType: child,
                    otherMember: child.GetDataMember(reverse.ChildForeignKey.Navigation),
                    thisKey: Members(this, reverse.ThisKey),
                    otherKey: Members(child, reverse.OtherKey),
                    isForeignKey: false,
                    isMany: false,
                    isUnique: true,
                    deleteOnNull: false));
            }

            return associations;
        }
    }

    /// <summary>
    /// A mapped member of an entity type - a column, or an association
    /// (navigation property) - as LINQ to SQL's MetaDataMember describes it.
    /// </summary>
    public sealed class MetaDataMember
    {
        private readonly PropertyInfo _property;

        /// <summary>Creates the mapping of a member.</summary>
        /// <param name="declaringType">The entity type the member is mapped on.</param>
        /// <param name="property">The property.</param>
        /// <param name="isAssociation">True for a navigation property.</param>
        internal MetaDataMember(MetaType declaringType, PropertyInfo property, bool isAssociation)
        {
            DeclaringType = declaringType;
            _property = property;
            IsAssociation = isAssociation;
        }

        /// <summary>The entity type the member is mapped on.</summary>
        public MetaType DeclaringType { get; }

        /// <summary>The property.</summary>
        public MemberInfo Member => _property;

        /// <summary>The property's name.</summary>
        public string Name => _property.Name;

        /// <summary>The member's position among the type's <see cref="MetaType.DataMembers"/>.</summary>
        public int Ordinal { get; internal set; }

        /// <summary>The property's type.</summary>
        public Type Type => _property.PropertyType;

        /// <summary>True: every mapped member is stored in, or loaded from, the database.</summary>
        public bool IsPersistent => true;

        /// <summary>True for a navigation property; false for a column.</summary>
        public bool IsAssociation { get; }

        /// <summary>The association of a navigation property, or null for a column.</summary>
        public MetaAssociation? Association =>
            IsAssociation ? DeclaringType.Associations.FirstOrDefault(a => ReferenceEquals(a.ThisMember, this)) : null;

        /// <summary>True for a navigation property, which is loaded when it is first read (or by load options).</summary>
        public bool IsDeferred => IsAssociation;

        /// <summary>The column's name ([Column("name")], or the property name); the property name for an association.</summary>
        public string MappedName => IsAssociation ? Name : EntityMapping.GetColumnName(_property);

        /// <summary>True for a key column.</summary>
        public bool IsPrimaryKey =>
            !IsAssociation && DeclaringType.Metadata.EffectiveKeyProperties.Any(p => p.Name == Name);

        /// <summary>
        /// True if the database generates the column's value: an identity key,
        /// a [Timestamp] version, or a column marked [DatabaseGenerated(Identity)]
        /// or [DatabaseGenerated(Computed)].
        /// </summary>
        public bool IsDbGenerated
        {
            get
            {
                if (IsAssociation)
                    return false;

                if (IsPrimaryKey)
                    return DeclaringType.Metadata.EffectiveKeyProperties.Count == 1 && EntityMapping.IsDatabaseGenerated(_property);

                return EntityMapping.IsGeneratedColumn(_property);
            }
        }

        /// <summary>True for the version member: marked [Timestamp].</summary>
        public bool IsVersion => !IsAssociation && EntityMapping.IsVersion(_property);

        /// <summary>True for the discriminator column of an inheritance hierarchy.</summary>
        public bool IsDiscriminator => !IsAssociation && DeclaringType.Metadata.Inheritance?.DiscriminatorProperty.Name == Name;

        /// <summary>
        /// True if the column can hold NULL: a Nullable&lt;T&gt;, or a reference
        /// type not marked [Required]. A key or discriminator never can. For an
        /// association, true unless it is a reference whose foreign key cannot
        /// be NULL.
        /// </summary>
        public bool CanBeNull
        {
            get
            {
                if (IsAssociation)
                    return Association is not { IsForeignKey: true } association || association.IsNullable;

                if (IsPrimaryKey || IsDiscriminator)
                    return false;

                if (Nullable.GetUnderlyingType(Type) is not null)
                    return true;

                return !Type.IsValueType && !_property.IsDefined(typeof(RequiredAttribute), inherit: true);
            }
        }

        /// <summary>When the column is concurrency-checked ([UpdateCheck]; Always by default). Never for an association.</summary>
        public UpdateCheck UpdateCheck => IsAssociation ? UpdateCheck.Never : EntityMapping.GetUpdateCheck(_property);

        /// <summary>
        /// The column's SQL Server type: [Column(TypeName = "...")] if given,
        /// otherwise the type DataContext.CreateDatabase gives it (NVARCHAR(MAX),
        /// or NVARCHAR(n) with [MaxLength(n)] or [StringLength(n)]; INT; BIT;
        /// DECIMAL(29, 4); DATETIME; ROWVERSION for a byte[] [Timestamp]; and so
        /// on). Null for an association.
        /// </summary>
        public string? DbType =>
            IsAssociation ? null : _property.GetCustomAttribute<ColumnAttribute>()?.TypeName ?? ColumnTypes.For(_property);

        /// <summary>Returns the declaring type and member name.</summary>
        public override string ToString() => DeclaringType.Name + "." + Name;
    }

    /// <summary>
    /// A relationship between two entity types, seen from one side, as LINQ
    /// to SQL's MetaAssociation describes it.
    /// </summary>
    public sealed class MetaAssociation
    {
        /// <summary>Creates an association.</summary>
        /// <param name="thisMember">The navigation property on this side.</param>
        /// <param name="otherType">The entity type on the other side.</param>
        /// <param name="otherMember">The navigation property on the other side, or null.</param>
        /// <param name="thisKey">The key columns on this side.</param>
        /// <param name="otherKey">The key columns on the other side.</param>
        /// <param name="isForeignKey">True if this side holds the foreign key.</param>
        /// <param name="isMany">True if this side holds a collection.</param>
        /// <param name="isUnique">True for a one-to-one relationship.</param>
        /// <param name="deleteOnNull">True if the navigation property is marked [DeleteOnNull].</param>
        internal MetaAssociation(MetaDataMember thisMember, MetaType otherType, MetaDataMember? otherMember,
            IReadOnlyList<MetaDataMember> thisKey, IReadOnlyList<MetaDataMember> otherKey, bool isForeignKey, bool isMany, bool isUnique, bool deleteOnNull)
        {
            IsUnique = isUnique;
            ThisMember = thisMember;
            OtherType = otherType;
            OtherMember = otherMember;
            ThisKey = thisKey;
            OtherKey = otherKey;
            IsForeignKey = isForeignKey;
            IsMany = isMany;
            DeleteOnNull = deleteOnNull;
        }

        /// <summary>The navigation property on this side.</summary>
        public MetaDataMember ThisMember { get; }

        /// <summary>The entity type on the other side.</summary>
        public MetaType OtherType { get; }

        /// <summary>The navigation property on the other side, or null if that side has none.</summary>
        public MetaDataMember? OtherMember { get; }

        /// <summary>The columns on this side that hold the key: the foreign key on the child side, the key on the parent side.</summary>
        public IReadOnlyList<MetaDataMember> ThisKey { get; }

        /// <summary>The matching columns on the other side.</summary>
        public IReadOnlyList<MetaDataMember> OtherKey { get; }

        /// <summary>True on the child side, which holds the foreign key.</summary>
        public bool IsForeignKey { get; }

        /// <summary>True on the parent side, whose navigation property is a collection.</summary>
        public bool IsMany { get; }

        /// <summary>True if the relationship is optional on this side: a collection, the parent's side of a one-to-one relationship, or a foreign key that can be NULL.</summary>
        public bool IsNullable => !IsForeignKey || ThisKey.Any(k => k.CanBeNull);

        /// <summary>True for a one-to-one relationship: a reference marked [InverseProperty] on one side, [ForeignKey] on the other.</summary>
        public bool IsUnique { get; }

        /// <summary>True if the foreign key refers to the other entity's primary key; false when [OtherKey] names other properties.</summary>
        public bool IsPrimaryKeyReference => !IsForeignKey || OtherKey.All(k => k.IsPrimaryKey) && OtherKey.Count == OtherType.IdentityMembers.Count;

        /// <summary>True if the navigation property is marked [DeleteOnNull].</summary>
        public bool DeleteOnNull { get; }

        /// <summary>Returns the navigation property.</summary>
        public override string ToString() => ThisMember.ToString();
    }

    /// <summary>
    /// A database function method of a context - a stored procedure, or a
    /// scalar or table-valued function - marked [Function], as LINQ to SQL's
    /// MetaFunction describes it.
    /// </summary>
    public sealed class MetaFunction
    {
        private readonly FunctionAttribute _attribute;

        /// <summary>Creates the mapping of a function method.</summary>
        /// <param name="model">The model.</param>
        /// <param name="method">The method.</param>
        /// <param name="attribute">Its [Function] attribute.</param>
        internal MetaFunction(MetaModel model, MethodInfo method, FunctionAttribute attribute)
        {
            Model = model;
            Method = method;
            _attribute = attribute;
            Parameters = method.GetParameters().Select(p => new MetaParameter(p)).ToList();
        }

        /// <summary>The model the function belongs to.</summary>
        public MetaModel Model { get; }

        /// <summary>The method.</summary>
        public MethodInfo Method { get; }

        /// <summary>The method's name.</summary>
        public string Name => Method.Name;

        /// <summary>The database name of the procedure or function: [Function(Name = "...")], or the method name.</summary>
        public string MappedName => string.IsNullOrEmpty(_attribute.Name) ? Method.Name : _attribute.Name!;

        /// <summary>True for a function that can be used inside a query - a scalar or table-valued function; false for a stored procedure.</summary>
        public bool IsComposable => _attribute.IsComposable;

        /// <summary>The method's parameters.</summary>
        public IReadOnlyList<MetaParameter> Parameters { get; }

        /// <summary>True if the method returns <see cref="IMultipleResults"/>.</summary>
        public bool HasMultipleResults => Method.ReturnType == typeof(IMultipleResults);

        /// <summary>
        /// The types of the rows the method returns: those named by
        /// [ResultType] for <see cref="IMultipleResults"/>, otherwise the row
        /// type of its ISingleResult&lt;T&gt; or IQueryable&lt;T&gt;; empty for a
        /// method that returns no rows.
        /// </summary>
        public IReadOnlyList<Type> ResultRowTypes
        {
            get
            {
                var declared = Method.GetCustomAttributes<ResultTypeAttribute>().Select(a => a.Type).ToList();
                if (declared.Count > 0)
                    return declared;

                var returnType = Method.ReturnType;
                if (returnType.IsGenericType &&
                    (returnType.GetGenericTypeDefinition() == typeof(ISingleResult<>) || returnType.GetGenericTypeDefinition() == typeof(IQueryable<>)))
                    return new[] { returnType.GetGenericArguments()[0] };

                return Array.Empty<Type>();
            }
        }

        /// <summary>Returns the method's name.</summary>
        public override string ToString() => Name;
    }

    /// <summary>A parameter of a database function method, as LINQ to SQL's MetaParameter describes it.</summary>
    public sealed class MetaParameter
    {
        private readonly ParameterAttribute? _attribute;

        /// <summary>Creates the mapping of a parameter.</summary>
        /// <param name="parameter">The parameter.</param>
        internal MetaParameter(ParameterInfo parameter)
        {
            Parameter = parameter;
            _attribute = parameter.GetCustomAttribute<ParameterAttribute>();
        }

        /// <summary>The parameter.</summary>
        public ParameterInfo Parameter { get; }

        /// <summary>The parameter's name.</summary>
        public string Name => Parameter.Name ?? "";

        /// <summary>The database parameter's name, without the @: [Parameter(Name = "...")], or the parameter's own name.</summary>
        public string MappedName => (string.IsNullOrEmpty(_attribute?.Name) ? Name : _attribute!.Name!).TrimStart('@');

        /// <summary>The parameter's type (for a ref or out parameter, the type it refers to).</summary>
        public Type ParameterType => Parameter.ParameterType.IsByRef ? Parameter.ParameterType.GetElementType()! : Parameter.ParameterType;

        /// <summary>True for a ref or out parameter, which is sent as an OUTPUT parameter.</summary>
        public bool IsOutput => Parameter.ParameterType.IsByRef;

        /// <summary>The database type given with [Parameter(DbType = "...")], or null.</summary>
        public string? DbType => _attribute?.DbType;

        /// <summary>Returns the parameter's name.</summary>
        public override string ToString() => Name;
    }

    /// <summary>The SQL Server type a column is given when none is declared with [Column(TypeName = "...")].</summary>
    internal static class ColumnTypes
    {
        /// <summary>The SQL Server type of a column property.</summary>
        /// <param name="property">The column property.</param>
        internal static string For(PropertyInfo property)
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type.IsEnum)
                type = Enum.GetUnderlyingType(type);

            if (type == typeof(byte[]) && EntityMapping.IsVersion(property))
                return "ROWVERSION";

            var maxLength = property.GetCustomAttribute<MaxLengthAttribute>()?.Length
                ?? property.GetCustomAttribute<StringLengthAttribute>()?.MaximumLength;

            string Sized(string name) =>
                name + "(" + (maxLength is int length && length > 0 ? length.ToString(CultureInfo.InvariantCulture) : "MAX") + ")";

            if (type == typeof(string)) return Sized("NVARCHAR");
            if (type == typeof(byte[])) return Sized("VARBINARY");
            if (type == typeof(bool)) return "BIT";
            if (type == typeof(byte)) return "TINYINT";
            if (type == typeof(sbyte) || type == typeof(short)) return "SMALLINT";
            if (type == typeof(ushort) || type == typeof(int)) return "INT";
            if (type == typeof(uint) || type == typeof(long)) return "BIGINT";
            if (type == typeof(ulong)) return "DECIMAL(20, 0)";
            if (type == typeof(float)) return "REAL";
            if (type == typeof(double)) return "FLOAT";
            if (type == typeof(decimal)) return "DECIMAL(29, 4)";
            if (type == typeof(char)) return "NCHAR(1)";
            if (type == typeof(DateTime)) return "DATETIME";
            if (type == typeof(DateTimeOffset)) return "DATETIMEOFFSET";
            if (type == typeof(TimeSpan)) return "TIME";
            if (type == typeof(Guid)) return "UNIQUEIDENTIFIER";
#if NET6_0_OR_GREATER
            if (type == typeof(DateOnly)) return "DATE";
            if (type == typeof(TimeOnly)) return "TIME";
#endif
            return "SQL_VARIANT";
        }
    }
}
