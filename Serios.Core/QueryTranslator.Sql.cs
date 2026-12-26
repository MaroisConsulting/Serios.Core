using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Serios.Core
{
    /// <summary>
    /// The SQL-writing half of the query translator: statements and their
    /// FROM clauses (including the joins navigation properties need),
    /// conditions, values, functions and correlated subqueries.
    /// </summary>
    internal sealed partial class QueryTranslator
    {
        /// <summary>SQL Server allows 2100 parameters per command; stay well inside that.</summary>
        private const int MaxInListItems = 1000;

        /// <summary>The parameters of the statement being written.</summary>
        private List<KeyValuePair<string, object?>> _parameters = new();

        /// <summary>
        /// The number of subqueries written so far; compared before and after
        /// translating a value, it tells whether the value contains one.
        /// </summary>
        private int _subqueryCount;

        // ---- statements --------------------------------------------------------------------

        /// <summary>
        /// One SELECT of a model. The WHERE, GROUP BY and HAVING clauses, the
        /// ordering and (already, in the caller) the SELECT list are written
        /// first, because they can add the joins a navigation property needs;
        /// the FROM clause is written last, so it includes them all.
        /// </summary>
        /// <param name="model">The query.</param>
        /// <param name="selectList">The SELECT list.</param>
        /// <param name="distinct">True for SELECT DISTINCT.</param>
        /// <param name="includeOrdering">True to write the model's ORDER BY.</param>
        private string SelectStatement(QueryModel model, string selectList, bool distinct, bool includeOrdering)
        {
            var where = WhereClause(model);
            var groupBy = GroupByClause(model);
            var having = HavingClause(model);
            var orderBy = includeOrdering ? OrderBy(model) : null;
            var from = FromClause(model);

            return _context.FormatSelectSql(selectList, distinct, from + where + groupBy + having, orderBy, model.Skip, model.Take);
        }

        /// <summary>" WHERE ..." for a model (its conditions, its correlation and its inheritance filters), or "".</summary>
        /// <param name="model">The query.</param>
        private string WhereClause(QueryModel model)
        {
            var conditions = new List<string>();

            if (model.Correlation is not null)
                conditions.Add(Condition(model.Correlation, model));

            foreach (var where in model.Wheres)
                conditions.Add(Condition(where, model));

            // A derived class of an inheritance hierarchy only sees its own rows. A
            // LEFT OUTER JOIN gets its filter in its ON clause instead (see FromClause).
            foreach (var source in model.Sources.ToList())
            {
                if (source.Kind is JoinKind.Left or JoinKind.Navigation) continue;

                var filter = InheritanceFilter(source);
                if (filter is not null)
                    conditions.Add(filter);
            }

            return conditions.Count == 0
                ? ""
                : " WHERE " + string.Join(" AND ", conditions.Select(c => "(" + c + ")"));
        }

        /// <summary>" GROUP BY ..." for a grouped model: each part of the grouping key; or "".</summary>
        /// <param name="model">The query.</param>
        private string GroupByClause(QueryModel model)
        {
            var keys = GroupKeySql(model);
            return keys.Count == 0 ? "" : " GROUP BY " + string.Join(", ", keys);
        }

        /// <summary>
        /// The SQL of each part of a grouped model's key - each member of a
        /// composite key - leaving out parts that do not depend on the row.
        /// </summary>
        /// <param name="model">The query.</param>
        private List<string> GroupKeySql(QueryModel model)
        {
            var keys = new List<string>();
            if (!model.IsGrouped)
                return keys;

            var key = model.GroupKey!;
            var parts = DerivedTable.MembersOf(key) is { } names ? DerivedTable.MemberValues(key, names) : new[] { key };

            foreach (var part in parts)
            {
                if (IsEntity(part.Type))
                    throw new NotSupportedException("Grouping by an entity is not supported. Group by its key instead (x => x.Parent.Id, or x => x.ParentId).");

                if (HasFreeParameters(part))
                    keys.Add(Value(part, model));
            }

            return keys;
        }

        /// <summary>" HAVING ..." for a grouped model's conditions, or "".</summary>
        /// <param name="model">The query.</param>
        private string HavingClause(QueryModel model)
        {
            if (model.Havings.Count == 0)
                return "";

            var conditions = model.Havings.Select(h => "(" + Condition(ExpandGroupKey(h, model), model) + ")");
            return " HAVING " + string.Join(" AND ", conditions);
        }

        /// <summary>
        /// "FROM ... JOIN ..." for a model. The join behind a navigation
        /// property only refers to the table it starts from, so it is written
        /// as soon as that table has been; an explicit join's ON condition can
        /// itself need such joins, which are written before it.
        /// </summary>
        /// <param name="model">The query.</param>
        private string FromClause(QueryModel model)
        {
            var sql = new StringBuilder();
            var written = new HashSet<QuerySource>();

            void Write(QuerySource source, string? on)
            {
                switch (source.Kind)
                {
                    case JoinKind.From:
                        sql.Append("FROM ");
                        break;
                    case JoinKind.Cross:
                        sql.Append(" CROSS JOIN ");
                        break;
                    case JoinKind.Inner:
                        sql.Append(" INNER JOIN ");
                        break;
                    case JoinKind.Left:
                    case JoinKind.Navigation:
                        sql.Append(" LEFT OUTER JOIN ");
                        break;
                }

                sql.Append(TableSql(source)).Append(" AS ").Append(source.Alias);
                if (on is not null)
                    sql.Append(" ON ").Append(on);

                written.Add(source);
            }

            // The ON condition of a join, with a derived class's filter for a LEFT OUTER JOIN.
            string On(QuerySource source)
            {
                var on = Condition(source.JoinCondition!, model);
                if (source.Kind is not (JoinKind.Left or JoinKind.Navigation))
                    return on;

                var filter = InheritanceFilter(source);
                return filter is null ? on : "(" + on + ") AND " + filter;
            }

            // Writes every navigation join whose starting table has been written,
            // including those that appear while their own ON conditions are written.
            void WriteReadyJoins()
            {
                bool progress = true;
                while (progress)
                {
                    progress = false;
                    foreach (var source in model.Sources.ToList())
                    {
                        if (source.Kind != JoinKind.Navigation || written.Contains(source) || source.Parent is null || !written.Contains(source.Parent))
                            continue;

                        Write(source, On(source));
                        progress = true;
                    }
                }
            }

            Write(model.Sources[0], null);
            WriteReadyJoins();

            for (int i = 1; i < model.Sources.Count; i++)
            {
                var source = model.Sources[i];
                if (written.Contains(source) || source.Kind == JoinKind.Navigation)
                    continue;

                int sourcesBefore = model.Sources.Count;
                var on = source.Kind is JoinKind.Inner or JoinKind.Left ? On(source) : null;

                // A navigation property of this very table, used in its own ON condition,
                // would need a join that can only come after it.
                if (model.Sources.Skip(sourcesBefore).Any(s => ReferenceEquals(s.Parent, source)))
                    throw new NotSupportedException(
                        "A join condition cannot use a navigation property of the table being joined. Join that table explicitly instead.");

                WriteReadyJoins();
                Write(source, on);
                WriteReadyJoins();
            }

            if (model.Sources.Any(s => !written.Contains(s)))
                throw new NotSupportedException("A navigation property in a join condition refers to a table joined after it.");

            return sql.ToString();
        }

        /// <summary>The table a source reads: its database table, or "(SELECT ...)" for a derived table.</summary>
        /// <param name="source">The source.</param>
        private string TableSql(QuerySource source)
        {
            var derived = source.Derived;
            if (derived is null && source.Function is { } function)
                return function.FunctionName + "(" + string.Join(", ", function.Arguments.Select(AddParameter)) + ")";

            if (derived is null)
                return source.Meta!.TableName;

            if (derived.SetOperator is null)
                return "(" + DerivedSelect(derived.First, derived, insideSetOperation: false) + ")";

            return "(" + DerivedSelect(derived.First, derived, insideSetOperation: true) + " " + derived.SetOperator + " " +
                   DerivedSelect(derived.Second!, derived, insideSetOperation: true) + ")";
        }

        /// <summary>
        /// The SELECT of one query of a derived table, with the columns its
        /// shape calls for. Inside a set operation, a query with its own
        /// ordering and paging is wrapped once more, as UNION and the like do
        /// not allow them on their parts.
        /// </summary>
        /// <param name="model">The query.</param>
        /// <param name="derived">The derived table.</param>
        /// <param name="insideSetOperation">True for a part of UNION, INTERSECT or EXCEPT.</param>
        private string DerivedSelect(QueryModel model, DerivedTable derived, bool insideSetOperation)
        {
            string selectList;
            switch (derived.Shape)
            {
                case DerivedShape.Entity:
                {
                    var row = ResolveSource(model.Body, model)
                        ?? throw new NotSupportedException($"'{model.Body}' cannot be read as a whole entity here.");

                    selectList = insideSetOperation
                        ? string.Join(", ", EntityColumns(row.Source).Select(c => c + " AS " + c.Substring(row.Source.Alias.Length + 1)))
                        : row.Source.Alias + ".*";
                    break;
                }

                case DerivedShape.Members:
                {
                    var values = DerivedTable.MemberValues(ExpandGroupKey(model.Body, model), derived.Members);
                    selectList = string.Join(", ", values.Select((v, i) =>
                    {
                        if (IsEntity(v.Type))
                            throw new NotSupportedException(
                                $"'{derived.Members[i]}' is a whole entity; a projection used as a derived table (after Take, in a Union, ...) can only hold values.");

                        return Value(v, model) + " AS [m" + i.ToString(CultureInfo.InvariantCulture) + "]";
                    }));
                    break;
                }

                default:
                    selectList = Value(ExpandGroupKey(model.Body, model), model) + " AS [v]";
                    break;
            }

            var sql = SelectStatement(model, selectList, model.Distinct, includeOrdering: model.IsPaged);
            return insideSetOperation && model.IsPaged
                ? "SELECT * FROM (" + sql + ") AS " + NextDerivedAlias()
                : sql;
        }

        /// <summary>
        /// Every column of an entity source, as "[alias].[Column]", in a fixed
        /// order - for a class of an inheritance hierarchy, the columns of every
        /// class of it, so that both sides of a set operation line up.
        /// </summary>
        /// <param name="source">The source.</param>
        private static List<string> EntityColumns(QuerySource source)
        {
            var meta = source.Meta!;
            var types = meta.Inheritance is { } inheritance ? inheritance.AllTypes : new[] { meta.EntityType };

            var columns = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var type in types)
            {
                var typeMeta = EntityMetadata.For(type);
                foreach (var name in typeMeta.ColumnNames)
                {
                    var column = typeMeta.Column(name);
                    if (!columns.ContainsKey(column))
                        columns[column] = source.Alias + "." + column;
                }
            }

            return columns.Values.ToList();
        }

        /// <summary>
        /// "[alias].[Discriminator] IN (...)" for a derived class of a
        /// single-table inheritance hierarchy; null otherwise (and for a
        /// derived table, which filters its own rows).
        /// </summary>
        /// <param name="source">The source.</param>
        private string? InheritanceFilter(QuerySource source)
        {
            var meta = source.Meta;
            if (meta is null || source.Derived is not null)
                return null;

            var inheritance = meta.Inheritance;
            if (inheritance is null || meta.EntityType == inheritance.RootType)
                return null;

            return TypeFilter(source, meta.EntityType);
        }

        /// <summary>
        /// "[alias].[Discriminator] IN (...)": the rows of a source that are of
        /// the given class of its inheritance hierarchy, or one derived from it.
        /// </summary>
        /// <param name="source">The source.</param>
        /// <param name="type">The class.</param>
        private string TypeFilter(QuerySource source, Type type)
        {
            var meta = source.Meta!;
            var inheritance = meta.Inheritance!;

            var codes = inheritance.CodesFor(type);
            if (codes.Count == 0)
                return "1 = 0";

            var names = codes.Select(code => AddParameter(code)).ToList();
            return $"{source.Alias}.{meta.Column(inheritance.DiscriminatorProperty)} IN ({string.Join(", ", names)})";
        }

        /// <summary>The ORDER BY list, or null if the query is not ordered.</summary>
        /// <param name="model">The query.</param>
        private string? OrderBy(QueryModel model)
        {
            var keys = new List<string>();
            foreach (var (key, descending) in model.Orderings)
            {
                // A key that does not depend on the row does not change the order.
                if (!HasFreeParameters(key))
                    continue;

                var value = Value(ExpandGroupKey(key, model), model);
                keys.Add(descending ? value + " DESC" : value);
            }

            return keys.Count == 0 ? null : string.Join(", ", keys);
        }

        /// <summary>
        /// Works out how a projection is read: every column it uses - through
        /// navigation properties too - becomes a value column of the SELECT,
        /// as does every Count, Any, Sum, ... over a collection (a subquery,
        /// so there is no query per row); every row it uses as a whole entity
        /// is read as one; and the rest of the projection is compiled to run
        /// in memory on them.
        /// </summary>
        /// <param name="model">The query.</param>
        /// <param name="selectList">The SELECT list.</param>
        private ProjectionPlan BuildProjection(QueryModel model, out string selectList)
        {
            var values = Expression.Parameter(typeof(object[]), "values");
            var entities = Expression.Parameter(typeof(BaseEntity[]), "entities");

            var rewriter = new ProjectionRewriter(this, model, values, entities, model.Distinct);
            var body = rewriter.Visit(ExpandGroupKey(model.Body, model))!;

            var projectorType = typeof(Func<,,>).MakeGenericType(typeof(object[]), typeof(BaseEntity[]), model.Body.Type);
            var projector = Expression.Lambda(projectorType, body, values, entities).Compile();

            var parts = new List<string>();
            for (int i = 0; i < rewriter.Columns.Count; i++)
                parts.Add(rewriter.Columns[i] + " AS [c" + i.ToString(CultureInfo.InvariantCulture) + "]");

            var entitySources = rewriter.EntitySources.OrderBy(i => i).ToList();
            foreach (var index in entitySources)
            {
                // A marker column, so the source's columns can be found in the row.
                parts.Add("1 AS [" + EntityMarker(index) + "]");
                parts.Add(model.Sources[index].Alias + ".*");
            }

            if (parts.Count == 0)
                parts.Add("1 AS [c0]");

            selectList = string.Join(", ", parts);

            return new ProjectionPlan(
                rewriter.Columns.Count,
                entitySources.Select(i => (i, model.Sources[i].Parameter.Type)).ToList(),
                model.Sources.Count,
                projector);
        }

        // ---- rows, columns and navigation properties ---------------------------------------

        /// <summary>
        /// The source an expression stands for: a source parameter (of this
        /// query or a query around it), or a reference navigation property of
        /// one - for which the join to the related table is added to the query
        /// that owns the starting source. Null if the expression is not a row.
        /// </summary>
        /// <param name="e">The expression.</param>
        /// <param name="scope">The query the expression is used in.</param>
        private (QueryModel Owner, QuerySource Source)? ResolveSource(Expression e, QueryModel scope)
        {
            e = StripConvert(e);

            if (e is ParameterExpression parameter)
            {
                for (var model = scope; model is not null; model = model.Outer)
                {
                    var source = model.Find(parameter);
                    if (source is not null)
                        return (model, source);
                }

                return null;
            }

            if (e is MemberExpression { Member: PropertyInfo property } member && member.Expression is not null &&
                typeof(BaseEntity).IsAssignableFrom(property.PropertyType))
            {
                var parent = ResolveSource(member.Expression, scope);
                if (parent is null)
                    return null;

                var ownerType = member.Expression.Type;
                var ownerMeta = EntityMetadata.For(ownerType);
                var (owner, parentSource) = parent.Value;

                var foreignKey = ownerMeta.ForeignKeys.FirstOrDefault(fk => fk.Navigation.Name == property.Name);
                if (foreignKey is not null)
                    return (owner, ReferenceJoin(owner, parentSource, ownerType, property, foreignKey.ThisKey, foreignKey.OtherKey));

                // The parent's side of a one-to-one relationship: the row whose foreign key holds this row's key.
                var reverse = ownerMeta.ReverseReferences.FirstOrDefault(r => r.Navigation.Name == property.Name);
                if (reverse is not null)
                    return (owner, ReferenceJoin(owner, parentSource, ownerType, property, reverse.ThisKey, reverse.OtherKey));

                return null;
            }

            return null;
        }

        /// <summary>
        /// The LEFT OUTER JOIN behind a reference navigation property, added
        /// to the query once and reused: the related row whose key equals the
        /// property's foreign key. A missing related row reads as null, as in
        /// LINQ to SQL.
        /// </summary>
        /// <param name="owner">The query the join belongs to.</param>
        /// <param name="parent">The source the navigation property belongs to.</param>
        /// <param name="ownerType">The type that declares the navigation property.</param>
        /// <param name="navigation">The navigation property.</param>
        /// <param name="thisKey">The owner's properties the join matches on.</param>
        /// <param name="otherKey">The related entity's properties they equal, in the same order.</param>
        private QuerySource ReferenceJoin(QueryModel owner, QuerySource parent, Type ownerType, PropertyInfo navigation,
            IReadOnlyList<PropertyInfo> thisKey, IReadOnlyList<PropertyInfo> otherKey)
        {
            var key = (parent, navigation.Name);
            if (owner.ReferenceJoins.TryGetValue(key, out var existing))
                return existing;

            var target = NewSource(navigation.PropertyType);

            // The parent may be stored as a base class of the type that declares the property.
            Expression row = ownerType.IsAssignableFrom(parent.Parameter.Type)
                ? parent.Parameter
                : Expression.Convert(parent.Parameter, ownerType);

            Expression? on = null;
            for (int i = 0; i < thisKey.Count; i++)
            {
                var equal = Equal(Expression.Property(row, thisKey[i]), Expression.Property(target.Parameter, otherKey[i]));
                on = on is null ? equal : Expression.AndAlso(on, equal);
            }

            target.Kind = JoinKind.Navigation;
            target.JoinCondition = on;
            target.Parent = parent;

            owner.Sources.Add(target);
            owner.ReferenceJoins[key] = target;
            return target;
        }

        /// <summary>
        /// The SQL of an expression that is a column of a row - <c>x.Name</c>,
        /// <c>x.Parent.Name</c>, <c>((Derived)x).Extra</c> - or null if it is not one.
        /// </summary>
        /// <param name="e">The expression.</param>
        /// <param name="scope">The query the expression is used in.</param>
        private string? TryColumn(Expression e, QueryModel scope)
        {
            e = StripConvert(e);

            if (e is not MemberExpression { Member: PropertyInfo property } member || member.Expression is null)
                return null;

            // Only a scalar can be a column; this also avoids joining for a navigation property itself.
            if (typeof(BaseEntity).IsAssignableFrom(property.PropertyType) ||
                (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(EntitySet<>)))
                return null;

            var root = ResolveSource(member.Expression, scope);
            if (root is null)
                return null;

            var source = root.Value.Source;

            // A member of a derived table's rows that are objects: its column.
            if (source.Derived is { } derived && derived.Shape != DerivedShape.Entity)
            {
                if (derived.Shape == DerivedShape.Members && StripConvert(member.Expression) is ParameterExpression)
                {
                    for (int i = 0; i < derived.Members.Count; i++)
                    {
                        if (derived.Members[i] == property.Name)
                            return source.Alias + ".[m" + i.ToString(CultureInfo.InvariantCulture) + "]";
                    }
                }

                return null;
            }

            var meta = ColumnMeta(source.Meta!, property);
            return meta is null ? null : source.Alias + "." + meta.Column(property);
        }

        /// <summary>
        /// The metadata that maps a property to a column of a source's table:
        /// the source's own, or - for a property of a derived class in the
        /// same single-table hierarchy - the derived class's. Null if the
        /// property is not a column.
        /// </summary>
        /// <param name="meta">The source's metadata.</param>
        /// <param name="property">The property.</param>
        private static EntityMetadata? ColumnMeta(EntityMetadata meta, PropertyInfo property)
        {
            if (meta.ColumnNames.Contains(property.Name) && property.DeclaringType!.IsAssignableFrom(meta.EntityType))
                return meta;

            var declaring = property.DeclaringType;
            if (declaring is not null && declaring != meta.EntityType && meta.EntityType.IsAssignableFrom(declaring) &&
                typeof(BaseEntity).IsAssignableFrom(declaring))
            {
                var derived = EntityMetadata.For(declaring);
                if (derived.ColumnNames.Contains(property.Name))
                    return derived;
            }

            return null;
        }

        /// <summary>
        /// The key column standing for a row in a comparison of entities -
        /// for a navigation property, its own foreign key column, so no join
        /// is needed. Only entities with a single-column key can be compared.
        /// </summary>
        /// <param name="e">An entity-valued expression.</param>
        /// <param name="scope">The query the expression is used in.</param>
        private string KeyValue(Expression e, QueryModel scope)
        {
            var stripped = StripConvert(e);

            if (stripped is MemberExpression { Member: PropertyInfo property } member && member.Expression is not null)
            {
                var foreignKey = EntityMetadata.For(member.Expression.Type).ForeignKeys.FirstOrDefault(fk => fk.Navigation.Name == property.Name);
                if (foreignKey is not null && foreignKey.ScalarPropertyNames.Count == 1 && foreignKey.ReferencesPrimaryKey)
                {
                    var scalar = member.Expression.Type.GetProperty(foreignKey.ScalarPropertyNames[0], BindingFlags.Public | BindingFlags.Instance);
                    if (scalar is not null)
                    {
                        var column = TryColumn(Expression.Property(member.Expression, scalar), scope);
                        if (column is not null)
                            return column;
                    }
                }
            }

            var row = ResolveSource(stripped, scope) ?? throw Unsupported(e);
            var meta = row.Source.Meta ?? throw Unsupported(e);
            var keys = meta.EffectiveKeyProperties;
            if (keys.Count != 1)
                throw new NotSupportedException(
                    $"Comparing {meta.EntityType.Name} entities is supported only for a single-column key; compare their key properties instead.");

            return row.Source.Alias + "." + meta.Column(keys[0]);
        }

        /// <summary>The key value of an entity object used in a comparison, as a parameter.</summary>
        /// <param name="entity">The entity.</param>
        private string EntityKeyParameter(BaseEntity entity)
        {
            var keys = EntityMetadata.For(entity.GetType()).EffectiveKeyProperties;
            if (keys.Count != 1)
                throw new NotSupportedException(
                    $"Comparing {entity.GetType().Name} entities is supported only for a single-column key; compare their key properties instead.");

            return AddParameter(keys[0].GetValue(entity));
        }

        // ---- conditions ----------------------------------------------------------------------

        /// <summary>Translates a bool-valued expression to a SQL condition.</summary>
        /// <param name="e">The condition.</param>
        /// <param name="scope">The query it is used in.</param>
        private string Condition(Expression e, QueryModel scope)
        {
            // A condition that never touches a row (e.g. "flag && ...") is just a constant.
            if (!HasFreeParameters(e) && !UsesServerClock(e))
                return Evaluate(e) is true ? "1 = 1" : "1 = 0";

            switch (e.NodeType)
            {
                case ExpressionType.AndAlso:
                case ExpressionType.And when IsBool(e.Type):
                {
                    var b = (BinaryExpression)e;
                    return "(" + Condition(b.Left, scope) + " AND " + Condition(b.Right, scope) + ")";
                }

                case ExpressionType.OrElse:
                case ExpressionType.Or when IsBool(e.Type):
                {
                    var b = (BinaryExpression)e;
                    return "(" + Condition(b.Left, scope) + " OR " + Condition(b.Right, scope) + ")";
                }

                case ExpressionType.Not when IsBool(e.Type):
                    return "NOT (" + Condition(((UnaryExpression)e).Operand, scope) + ")";

                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                    return Comparison((BinaryExpression)e, scope);

                case ExpressionType.Convert:
                case ExpressionType.ConvertChecked:
                    if (IsBool(((UnaryExpression)e).Operand.Type))
                        return Condition(((UnaryExpression)e).Operand, scope);
                    break;

                case ExpressionType.MemberAccess:
                {
                    // x.Col.HasValue
                    var member = (MemberExpression)e;
                    if (member.Member.Name == "HasValue" && member.Expression is not null && Nullable.GetUnderlyingType(member.Expression.Type) is not null)
                        return Value(member.Expression, scope) + " IS NOT NULL";
                    break;
                }

                case ExpressionType.TypeIs:
                {
                    var test = (TypeBinaryExpression)e;
                    return TypeTest(test.Expression, test.TypeOperand, scope);
                }

                case ExpressionType.Call:
                {
                    var sql = CallCondition((MethodCallExpression)e, scope);
                    if (sql is not null)
                        return sql;
                    break;
                }
            }

            // Any other bool value: a bool column, x.Flag.Value, a ?: of bools ...
            if (IsBool(e.Type))
                return Value(e, scope) + " = 1";

            throw Unsupported(e);
        }

        /// <summary>
        /// A comparison. A side that does not depend on the row is sent as a
        /// parameter, and comparing with null becomes IS NULL / IS NOT NULL.
        /// Entities are compared by key; <c>string.Compare(a, b) &gt; 0</c> and
        /// <c>a.CompareTo(b) &gt; 0</c> compare the strings themselves.
        /// </summary>
        /// <param name="b">The comparison.</param>
        /// <param name="scope">The query it is used in.</param>
        private string Comparison(BinaryExpression b, QueryModel scope)
        {
            var op = b.NodeType switch
            {
                ExpressionType.Equal => "=",
                ExpressionType.NotEqual => "<>",
                ExpressionType.LessThan => "<",
                ExpressionType.LessThanOrEqual => "<=",
                ExpressionType.GreaterThan => ">",
                _ => ">=",
            };

            var left = b.Left;
            var right = b.Right;

            // (x as Derived) == null / != null: a test of the row's class.
            if (b.NodeType is ExpressionType.Equal or ExpressionType.NotEqual)
            {
                var (cast, other) = StripObjectConvert(left).NodeType == ExpressionType.TypeAs
                    ? (StripObjectConvert(left), right)
                    : (StripObjectConvert(right), left);

                if (cast.NodeType == ExpressionType.TypeAs && IsEntity(cast.Type) && !HasFreeParameters(other) && Evaluate(other) is null)
                {
                    var typeTest = TypeTest(((UnaryExpression)cast).Operand, cast.Type, scope);
                    return b.NodeType == ExpressionType.Equal ? "NOT (" + typeTest + ")" : typeTest;
                }
            }

            if (TryStringCompare(left, right, out var first, out var second))
            {
                left = first;
                right = second;
            }

            bool entities = IsEntity(StripConvert(left).Type) || IsEntity(StripConvert(right).Type);
            bool leftDepends = HasFreeParameters(left) || UsesServerClock(left);
            bool rightDepends = HasFreeParameters(right) || UsesServerClock(right);

            string Side(Expression side) => entities ? KeyValue(side, scope) : Value(side, scope);

            string Constant(object value) =>
                entities && value is BaseEntity entity ? EntityKeyParameter(entity) : AddParameter(value);

            if (leftDepends && !rightDepends)
            {
                var value = ComparedValue(left, Evaluate(right));
                return value is null
                    ? NullComparison(Side(left), b.NodeType)
                    : Side(left) + " " + op + " " + Constant(value);
            }

            if (!leftDepends && rightDepends)
            {
                var value = ComparedValue(right, Evaluate(left));
                return value is null
                    ? NullComparison(Side(right), b.NodeType)
                    : Constant(value) + " " + op + " " + Side(right);
            }

            return Side(left) + " " + op + " " + Side(right);
        }

        /// <summary>Removes a conversion to object around an expression.</summary>
        /// <param name="e">The expression.</param>
        private static Expression StripObjectConvert(Expression e) =>
            e is UnaryExpression { NodeType: ExpressionType.Convert } convert && convert.Type == typeof(object) ? convert.Operand : e;

        /// <summary>
        /// "x is T": true for every row when the row's own class is T or
        /// derives from it; for a class of the row's inheritance hierarchy, a
        /// test of the discriminator; false otherwise.
        /// </summary>
        /// <param name="operand">The row tested.</param>
        /// <param name="type">The class tested for.</param>
        /// <param name="scope">The query it is used in.</param>
        private string TypeTest(Expression operand, Type type, QueryModel scope)
        {
            var row = ResolveSource(operand, scope) ?? throw Unsupported(operand);
            var meta = row.Source.Meta ?? throw Unsupported(operand);

            if (type.IsAssignableFrom(meta.EntityType))
                return KeyValue(operand, scope) + " IS NOT NULL";

            if (meta.Inheritance is null || !meta.EntityType.IsAssignableFrom(type))
                return "1 = 0";

            return TypeFilter(row.Source, type);
        }

        /// <summary>
        /// A comparison with null: IS NULL for ==, IS NOT NULL for !=, and
        /// false for the others, as for .NET's lifted operators.
        /// </summary>
        /// <param name="value">The SQL of the other side.</param>
        /// <param name="type">The comparison.</param>
        private static string NullComparison(string value, ExpressionType type) => type switch
        {
            ExpressionType.Equal => value + " IS NULL",
            ExpressionType.NotEqual => value + " IS NOT NULL",
            _ => "1 = 0",
        };

        /// <summary>
        /// Recognises <c>string.Compare(a, b)</c> or <c>a.CompareTo(b)</c>
        /// compared with 0, giving the two strings to compare directly.
        /// </summary>
        /// <param name="left">The comparison's left side.</param>
        /// <param name="right">The comparison's right side.</param>
        /// <param name="a">The first string.</param>
        /// <param name="b">The second string.</param>
        private static bool TryStringCompare(Expression left, Expression right, out Expression a, out Expression b)
        {
            a = left;
            b = right;

            if (left is not MethodCallExpression call || HasFreeParameters(right) || !Equals(Evaluate(right), 0))
                return false;

            if (call.Method.DeclaringType == typeof(string) && call.Method.Name == "Compare" && call.Object is null &&
                call.Arguments.Count == 2)
            {
                a = call.Arguments[0];
                b = call.Arguments[1];
                return true;
            }

            if (call.Method.Name == "CompareTo" && call.Object is not null && call.Object.Type == typeof(string) &&
                call.Arguments.Count == 1 && call.Arguments[0].Type == typeof(string))
            {
                a = call.Object;
                b = call.Arguments[0];
                return true;
            }

            return false;
        }

        /// <summary>
        /// The condition for a bool-returning method call, or null if the
        /// call is not one Serios translates as a condition.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <param name="scope">The query it is used in.</param>
        private string? CallCondition(MethodCallExpression call, QueryModel scope)
        {
            var method = call.Method;
            var args = call.Arguments;

            // g.Any(...), g.All(...) over a group of a grouped query
            var aggregate = GroupAggregate(call, scope, out bool aggregateIsCondition);
            if (aggregate is not null && aggregateIsCondition)
                return aggregate;

            // x.Children.Any(...), x.Children.All(...), table.Any(...)
            if ((method.DeclaringType == typeof(Enumerable) || method.DeclaringType == typeof(Queryable)) &&
                (method.Name == "Any" || method.Name == "All"))
            {
                var sql = Subquery(call, scope);
                if (sql is not null)
                    return sql;
            }

            if (method.DeclaringType == typeof(string))
            {
                // x.Name.Contains("a") / StartsWith / EndsWith
                if (call.Object is not null && args.Count == 1 && args[0].Type == typeof(string) &&
                    (method.Name == "Contains" || method.Name == "StartsWith" || method.Name == "EndsWith"))
                    return StringMatch(call.Object, args[0], method.Name, scope);

                if (call.Object is null && args.Count == 1 && method.Name == "IsNullOrEmpty")
                {
                    var value = Value(args[0], scope);
                    return "(" + value + " IS NULL OR " + value + " = '')";
                }

                if (call.Object is null && args.Count == 1 && method.Name == "IsNullOrWhiteSpace")
                {
                    var value = Value(args[0], scope);
                    return "(" + value + " IS NULL OR " + Function(SqlFunction.Trim, value) + " = '')";
                }
            }

            // a.Equals(b), object.Equals(a, b), string.Equals(a, b)
            if (method.Name == "Equals" && method.ReturnType == typeof(bool))
            {
                if (call.Object is not null && args.Count == 1)
                    return Equality(call.Object, args[0], scope);

                if (call.Object is null && args.Count == 2)
                    return Equality(args[0], args[1], scope);
            }

            // SqlMethods.Like(x.Name, "A%")
            if (method.DeclaringType == typeof(SqlMethods) && method.Name == nameof(SqlMethods.Like))
            {
                var sql = Value(args[0], scope) + " LIKE " + Value(args[1], scope);
                if (args.Count == 3)
                {
                    var escape = Evaluate(args[2]) is char c ? c : '\\';
                    sql += " ESCAPE '" + (escape == '\'' ? "''" : escape.ToString()) + "'";
                }

                return sql;
            }

            // list.Contains(x.Id) / array.Contains(x.Id) / Enumerable.Contains(list, x.Id)  ->  IN (...)
            if (method.Name == "Contains")
            {
                Expression? collection = null;
                Expression? item = null;

                if (call.Object is null && args.Count == 2)
                {
                    collection = args[0];
                    item = args[1];
                }
                else if (call.Object is not null && args.Count == 1 && call.Object.Type != typeof(string))
                {
                    collection = call.Object;
                    item = args[0];
                }

                // Compiled with C# 14, array.Contains(x) binds to MemoryExtensions.Contains(span, x), so the
                // array reaches us converted to a span. Undo that and handle it like Enumerable.Contains.
                if (collection is not null)
                    collection = UnwrapSpanConversion(collection);

                if (collection is not null && item is not null)
                {
                    // Another query, or a collection of the row: item IN (SELECT ...).
                    if (typeof(IQueryable).IsAssignableFrom(collection.Type) || HasFreeParameters(collection))
                    {
                        var sub = TranslateCollection(collection, scope);
                        if (sub is not null)
                            return InSubquery(item, sub, scope);
                    }

                    // A list of values: item IN (@a, @b, ...).
                    if (!HasFreeParameters(collection) && HasFreeParameters(item))
                        return In(collection, item, scope);
                }
            }

            return null;
        }

        /// <summary>
        /// Contains / StartsWith / EndsWith. A search text that does not depend
        /// on the row becomes a LIKE pattern with its wildcards escaped; one
        /// that does is found with IndexOf (EndsWith then is not supported).
        /// </summary>
        /// <param name="text">The string searched.</param>
        /// <param name="search">The text searched for.</param>
        /// <param name="method">Contains, StartsWith or EndsWith.</param>
        /// <param name="scope">The query it is used in.</param>
        private string StringMatch(Expression text, Expression search, string method, QueryModel scope)
        {
            if (!HasFreeParameters(search))
            {
                if (Evaluate(search) is not string argument)
                    throw new NotSupportedException($"{method} is not supported when the search text is null.");

                var escaped = EscapeLike(argument);
                var pattern = method == "Contains" ? "%" + escaped + "%"
                            : method == "StartsWith" ? escaped + "%"
                            : "%" + escaped;

                return Value(text, scope) + " LIKE " + AddParameter(pattern) + " ESCAPE '\\'";
            }

            var index = Function(SqlFunction.IndexOf, Value(text, scope), Value(search, scope));
            return method switch
            {
                "Contains" => index + " >= 0",
                "StartsWith" => index + " = 0",
                _ => throw new NotSupportedException("EndsWith with a search text taken from the row is not supported."),
            };
        }

        /// <summary>An equality between two values (Equals), with null meaning IS NULL.</summary>
        /// <param name="a">One value.</param>
        /// <param name="b">The other value.</param>
        /// <param name="scope">The query it is used in.</param>
        private string Equality(Expression a, Expression b, QueryModel scope)
        {
            a = StripConvert(a);
            b = StripConvert(b);

            if (IsEntity(a.Type) || IsEntity(b.Type))
            {
                // The same rules as ==.
                return Comparison(Expression.MakeBinary(ExpressionType.Equal, Expression.Convert(a, typeof(object)), Expression.Convert(b, typeof(object))), scope);
            }

            if (!HasFreeParameters(b) && Evaluate(b) is null)
                return Value(a, scope) + " IS NULL";

            if (!HasFreeParameters(a) && Evaluate(a) is null)
                return Value(b, scope) + " IS NULL";

            return Value(a, scope) + " = " + Value(b, scope);
        }

        /// <summary>"x IN (SELECT ...)": whether a value (or an entity, by key) is among a query's results.</summary>
        /// <param name="item">The value looked for.</param>
        /// <param name="sub">The query.</param>
        /// <param name="scope">The query the condition is used in.</param>
        private string InSubquery(Expression item, QueryModel sub, QueryModel scope)
        {
            var body = ExpandGroupKey(sub.Body, sub);
            bool entities = IsEntity(StripConvert(item).Type) || IsEntity(body.Type);

            string left;
            if (!HasFreeParameters(item))
            {
                var value = Evaluate(item);
                left = value is BaseEntity entity ? EntityKeyParameter(entity) : AddParameter(value);
            }
            else
            {
                left = entities ? KeyValue(item, scope) : Value(item, scope);
            }

            _subqueryCount++;

            // EXISTS (... AND value = item) rather than item IN (SELECT value ...): with a NULL among
            // the values, NOT IN would match nothing, where LINQ's !Contains is still true.
            if (!sub.IsPaged && !sub.Distinct && !sub.IsGrouped && TryEquality(body, item) is { } equality)
            {
                AddCondition(sub, equality);
                return "EXISTS (" + SelectStatement(sub, "1 AS [c0]", false, includeOrdering: false) + ")";
            }

            var right = entities ? KeyValue(body, sub) : Value(body, sub);
            return left + " IN (" + SelectStatement(sub, right, sub.Distinct, includeOrdering: sub.IsPaged) + ")";
        }

        /// <summary>
        /// "a == b" as an expression, for two values whose types allow it (the
        /// same type, a type and its Nullable, or two entities); null otherwise.
        /// </summary>
        /// <param name="a">One value.</param>
        /// <param name="b">The other value.</param>
        private static Expression? TryEquality(Expression a, Expression b)
        {
            if (IsEntity(a.Type) && IsEntity(StripConvert(b).Type))
                return Expression.Equal(Expression.Convert(a, typeof(object)), Expression.Convert(b, typeof(object)));

            if (a.Type == b.Type || Nullable.GetUnderlyingType(a.Type) == b.Type || Nullable.GetUnderlyingType(b.Type) == a.Type)
                return Equal(a, b);

            return null;
        }

        /// <summary>
        /// Turns an array that the C# 14 compiler converted to a Span or ReadOnlySpan (first-class span
        /// conversions) back into the array. A span cannot be evaluated or enumerated by the
        /// translator, so any other span expression is reported as unsupported. An expression that is
        /// not a span is returned unchanged. The span types are matched by name because System.Memory
        /// is not referenced on every target framework.
        /// </summary>
        /// <param name="collection">The collection expression of a Contains call.</param>
        private static Expression UnwrapSpanConversion(Expression collection)
        {
            var type = collection.Type;
            if (!type.IsGenericType || type.Namespace != "System" || (type.Name != "ReadOnlySpan`1" && type.Name != "Span`1"))
                return collection;

            if (collection is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert &&
                convert.Operand.Type.IsArray)
                return convert.Operand;

            if (collection is MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } call &&
                call.Arguments[0].Type.IsArray)
                return call.Arguments[0];

            throw new NotSupportedException(
                $"'{collection}' is a span, which cannot be used for an IN clause. Pass an array or a List instead, " +
                "or call Enumerable.Contains(array, value) explicitly.");
        }

        /// <summary>"x IN (@a, @b, ...)" for a list evaluated now.</summary>
        /// <param name="collection">The list.</param>
        /// <param name="item">The value looked for.</param>
        /// <param name="scope">The query it is used in.</param>
        private string In(Expression collection, Expression item, QueryModel scope)
        {
            var evaluated = Evaluate(collection);
            if (evaluated is string || evaluated is not IEnumerable values)
                throw new NotSupportedException($"'{collection}' did not evaluate to a list of values, so it cannot be used for an IN clause.");

            var items = new List<object?>();
            foreach (var value in values)
                items.Add(value);

            if (items.Count == 0)
                return "1 = 0";

            if (items.Count > MaxInListItems)
                throw new NotSupportedException(
                    $"An IN list of {items.Count} values is too large (limit {MaxInListItems}). Use ExecuteQuery with SQL instead.");

            return Value(item, scope) + " IN (" +
                   string.Join(", ", items.Select(v => v is BaseEntity entity ? EntityKeyParameter(entity) : AddParameter(ComparedValue(item, v)))) + ")";
        }

        /// <summary>
        /// A value compared with a column, in the form the column's SQL holds
        /// it: for an enum stored in a text column (see
        /// EntityMapping.IsEnumStoredAsString), the enum member's name - an
        /// enum comparison reaches the translator as a comparison of numbers;
        /// for a TimeSpan compared with the difference of two dates, its whole
        /// milliseconds. Any other value is returned unchanged.
        /// </summary>
        /// <param name="column">The column side of the comparison.</param>
        /// <param name="value">The value.</param>
        private static object? ComparedValue(Expression column, object? value)
        {
            if (value is TimeSpan span && IsDateDifference(StripConvert(column)))
                return (long)span.TotalMilliseconds;

            if (value is null || value is string)
                return value;

            if (StripConvert(column) is MemberExpression { Member: PropertyInfo property } && EntityMapping.IsEnumStoredAsString(property))
            {
                var enumType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                return Enum.ToObject(enumType, value).ToString();
            }

            return value;
        }

        // ---- values ------------------------------------------------------------------------

        /// <summary>Translates a value expression to SQL.</summary>
        /// <param name="e">The value.</param>
        /// <param name="scope">The query it is used in.</param>
        private string Value(Expression e, QueryModel scope)
        {
            // Anything that does not touch a row is evaluated once and sent as a parameter.
            if (!HasFreeParameters(e) && !UsesServerClock(e))
            {
                var value = Evaluate(e);
                return value is BaseEntity entity ? EntityKeyParameter(entity) : AddParameter(value);
            }

            switch (e)
            {
                case MemberExpression member:
                    return MemberValue(member, scope);

                case ParameterExpression parameter:
                {
                    if (ResolveSource(parameter, scope) is { } row && row.Source.Derived is { Shape: DerivedShape.Scalar })
                        return row.Source.Alias + ".[v]";

                    return KeyValue(parameter, scope);
                }

                case TypeBinaryExpression { NodeType: ExpressionType.TypeIs }:
                    return "CASE WHEN " + Condition(e, scope) + " THEN 1 ELSE 0 END";

                case UnaryExpression unary:
                    switch (unary.NodeType)
                    {
                        case ExpressionType.Convert:
                        case ExpressionType.ConvertChecked:
                        case ExpressionType.TypeAs:
                            if (IsEntity(unary.Type))
                                return KeyValue(unary, scope);
                            return Cast(Value(unary.Operand, scope), unary.Operand.Type, unary.Type);

                        case ExpressionType.Negate:
                        case ExpressionType.NegateChecked:
                            return "(-" + Value(unary.Operand, scope) + ")";

                        case ExpressionType.UnaryPlus:
                            return Value(unary.Operand, scope);

                        case ExpressionType.Not when IsBool(unary.Type):
                            return "CASE WHEN " + Condition(unary, scope) + " THEN 1 ELSE 0 END";
                    }
                    break;

                case BinaryExpression binary:
                    return BinaryValue(binary, scope);

                case ConditionalExpression conditional:
                    return "CASE WHEN " + Condition(conditional.Test, scope) +
                           " THEN " + Value(conditional.IfTrue, scope) +
                           " ELSE " + Value(conditional.IfFalse, scope) + " END";

                case MethodCallExpression call:
                    return CallValue(call, scope);
            }

            throw Unsupported(e);
        }

        /// <summary>A member read: a column, Nullable's Value / HasValue, a string's Length, a date part, a collection's Count, or an entity.</summary>
        /// <param name="member">The member read.</param>
        /// <param name="scope">The query it is used in.</param>
        private string MemberValue(MemberExpression member, QueryModel scope)
        {
            var column = TryColumn(member, scope);
            if (column is not null)
                return column;

            if (IsEntity(member.Type))
                return KeyValue(member, scope);

            // DateTime.Now, UtcNow and Today: the database server's clock, as in LINQ to SQL.
            if (IsServerClock(member))
            {
                return Function(member.Member.Name switch
                {
                    "Now" => SqlFunction.Now,
                    "UtcNow" => SqlFunction.UtcNow,
                    _ => SqlFunction.Today,
                });
            }

            var inner = member.Expression;
            if (inner is not null)
            {
                var name = member.Member.Name;
                var innerType = inner.Type;

                if (Nullable.GetUnderlyingType(innerType) is not null)
                {
                    if (name == "Value")
                        return Value(inner, scope);
                    if (name == "HasValue")
                        return "CASE WHEN " + Value(inner, scope) + " IS NOT NULL THEN 1 ELSE 0 END";
                }

                if (innerType == typeof(string) && name == "Length")
                    return Function(SqlFunction.Length, Value(inner, scope));

                if (innerType == typeof(DateTime))
                {
                    SqlFunction? part = name switch
                    {
                        "Year" => SqlFunction.Year,
                        "Month" => SqlFunction.Month,
                        "Day" => SqlFunction.Day,
                        "Hour" => SqlFunction.Hour,
                        "Minute" => SqlFunction.Minute,
                        "Second" => SqlFunction.Second,
                        "Millisecond" => SqlFunction.Millisecond,
                        "DayOfYear" => SqlFunction.DayOfYear,
                        "Date" => SqlFunction.Date,
                        "DayOfWeek" => SqlFunction.DayOfWeek,
                        "TimeOfDay" => SqlFunction.TimeOfDay,
                        _ => null,
                    };

                    if (part is not null)
                        return Function(part.Value, Value(inner, scope));
                }

                // (a - b).Days, .TotalHours and the like: worked out from the difference in milliseconds.
                if (innerType == typeof(TimeSpan) && IsDateDifference(StripConvert(inner)))
                {
                    var ms = Value(inner, scope);
                    var part = name switch
                    {
                        "Days" => "((" + ms + ") / 86400000)",
                        "Hours" => "(((" + ms + ") / 3600000) % 24)",
                        "Minutes" => "(((" + ms + ") / 60000) % 60)",
                        "Seconds" => "(((" + ms + ") / 1000) % 60)",
                        "Milliseconds" => "((" + ms + ") % 1000)",
                        "TotalDays" => "(CAST(" + ms + " AS FLOAT) / 86400000)",
                        "TotalHours" => "(CAST(" + ms + " AS FLOAT) / 3600000)",
                        "TotalMinutes" => "(CAST(" + ms + " AS FLOAT) / 60000)",
                        "TotalSeconds" => "(CAST(" + ms + " AS FLOAT) / 1000)",
                        "TotalMilliseconds" => "CAST(" + ms + " AS FLOAT)",
                        _ => null,
                    };

                    if (part is not null)
                        return part;
                }

                // x.Children.Count
                if (name == "Count" && innerType.IsGenericType && innerType.GetGenericTypeDefinition() == typeof(EntitySet<>))
                {
                    var sub = TranslateCollection(inner, scope);
                    if (sub is not null)
                    {
                        _subqueryCount++;
                        return "(" + SelectStatement(sub, "COUNT(*)", false, includeOrdering: false) + ")";
                    }
                }

                if (member.Member is PropertyInfo property && ResolveSource(inner, scope) is { } row)
                    throw new NotSupportedException(
                        $"'{property.Name}' is not a mapped column of {row.Source.Meta?.EntityType.Name ?? row.Source.Parameter.Type.Name}, so it cannot be used in a query.");
            }

            throw Unsupported(member);
        }

        /// <summary>Arithmetic, string concatenation, ??, and comparisons or logic used as a value.</summary>
        /// <param name="binary">The expression.</param>
        /// <param name="scope">The query it is used in.</param>
        private string BinaryValue(BinaryExpression binary, QueryModel scope)
        {
            string Operands(string op) => "(" + Value(binary.Left, scope) + " " + op + " " + Value(binary.Right, scope) + ")";

            switch (binary.NodeType)
            {
                case ExpressionType.Add:
                case ExpressionType.AddChecked:
                    if (binary.Type == typeof(string))
                        return Function(SqlFunction.Concat, Value(binary.Left, scope), Value(binary.Right, scope));
                    if (IsNumeric(binary.Type))
                        return Operands("+");
                    break;

                case ExpressionType.Subtract:
                case ExpressionType.SubtractChecked:
                    if (IsNumeric(binary.Type)) return Operands("-");

                    // a - b of two dates: a TimeSpan, held as the difference in milliseconds.
                    if (IsDateDifference(binary))
                        return Function(SqlFunction.DateTimeDifference, Value(binary.Left, scope), Value(binary.Right, scope));
                    break;

                case ExpressionType.Multiply:
                case ExpressionType.MultiplyChecked:
                    if (IsNumeric(binary.Type)) return Operands("*");
                    break;

                case ExpressionType.Divide:
                    if (IsNumeric(binary.Type)) return Operands("/");
                    break;

                case ExpressionType.Modulo:
                    if (IsNumeric(binary.Type)) return Operands("%");
                    break;

                case ExpressionType.And when !IsBool(binary.Type):
                    return Operands("&");

                case ExpressionType.Or when !IsBool(binary.Type):
                    return Operands("|");

                case ExpressionType.Coalesce:
                    return "COALESCE(" + Value(binary.Left, scope) + ", " + Value(binary.Right, scope) + ")";

                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                case ExpressionType.AndAlso:
                case ExpressionType.OrElse:
                case ExpressionType.And:
                case ExpressionType.Or:
                    return "CASE WHEN " + Condition(binary, scope) + " THEN 1 ELSE 0 END";
            }

            throw Unsupported(binary);
        }

        /// <summary>
        /// The value of a method call: string, date, Math and Nullable
        /// methods, aggregates over a collection (a subquery), and
        /// bool-returning calls (as 1 or 0).
        /// </summary>
        /// <param name="call">The call.</param>
        /// <param name="scope">The query it is used in.</param>
        private string CallValue(MethodCallExpression call, QueryModel scope)
        {
            var method = call.Method;
            var args = call.Arguments;
            var name = method.Name;

            // g.Count(), g.Sum(x => x.Qty), ... over a group of a grouped query
            var aggregate = GroupAggregate(call, scope, out bool aggregateIsCondition);
            if (aggregate is not null)
                return aggregateIsCondition ? "CASE WHEN " + aggregate + " THEN 1 ELSE 0 END" : aggregate;

            // A scalar function of the context, marked [Function(IsComposable = true)]: called in SQL.
            if (DataContext.ScalarFunctionName(method) is { } functionName)
            {
                if (call.Object is not null && HasFreeParameters(call.Object))
                    throw Unsupported(call);

                return functionName + "(" + string.Join(", ", args.Select(a => Value(a, scope))) + ")";
            }

            // x.Children.Count(), .Sum(c => c.Qty), table.Count(...)
            if (method.DeclaringType == typeof(Enumerable) || method.DeclaringType == typeof(Queryable))
            {
                var sql = Subquery(call, scope);
                if (sql is not null)
                    return name == "Any" || name == "All" ? "CASE WHEN " + sql + " THEN 1 ELSE 0 END" : sql;
            }

            if (method.DeclaringType == typeof(string))
            {
                var target = call.Object;

                if (target is null && name == "Concat")
                {
                    // string.Concat(a, b, ...) or string.Concat(params object[] / string[])
                    var parts = args.Count == 1 && args[0] is NewArrayExpression array ? array.Expressions : (IReadOnlyList<Expression>)args;
                    if (parts.All(p => p.Type == typeof(string) || p.Type == typeof(object)))
                        return Function(SqlFunction.Concat, parts.Select(p => Value(p, scope)).ToArray());
                }

                if (target is not null)
                {
                    // TrimStart() / TrimEnd() compile to a call with an empty params char[] on some frameworks.
                    bool noArguments = args.Count == 0 || (args.Count == 1 && args[0] is NewArrayExpression { Expressions.Count: 0 });

                    switch (name)
                    {
                        case "ToUpper" when args.Count == 0:
                        case "ToUpperInvariant":
                            return Function(SqlFunction.ToUpper, Value(target, scope));
                        case "ToLower" when args.Count == 0:
                        case "ToLowerInvariant":
                            return Function(SqlFunction.ToLower, Value(target, scope));
                        case "Trim" when noArguments:
                            return Function(SqlFunction.Trim, Value(target, scope));
                        case "TrimStart" when noArguments:
                            return Function(SqlFunction.TrimStart, Value(target, scope));
                        case "TrimEnd" when noArguments:
                            return Function(SqlFunction.TrimEnd, Value(target, scope));
                        case "Substring" when args.Count == 1:
                            return Function(SqlFunction.Substring, Value(target, scope), Value(args[0], scope));
                        case "Substring" when args.Count == 2:
                            return Function(SqlFunction.Substring, Value(target, scope), Value(args[0], scope), Value(args[1], scope));
                        case "IndexOf" when args.Count == 1 && args[0].Type == typeof(string):
                            return Function(SqlFunction.IndexOf, Value(target, scope), Value(args[0], scope));
                        case "Replace" when args.Count == 2 && args[0].Type == typeof(string):
                            return Function(SqlFunction.Replace, Value(target, scope), Value(args[0], scope), Value(args[1], scope));
                        case "IndexOf" when args.Count == 2 && args[0].Type == typeof(string) && args[1].Type == typeof(int):
                            return Function(SqlFunction.IndexOfFrom, Value(target, scope), Value(args[0], scope), Value(args[1], scope));
                        case "LastIndexOf" when args.Count == 1 && args[0].Type == typeof(string):
                            return Function(SqlFunction.LastIndexOf, Value(target, scope), Value(args[0], scope));
                        case "PadLeft" when args.Count is 1 or 2:
                        case "PadRight" when args.Count is 1 or 2:
                            return Function(name == "PadLeft" ? SqlFunction.PadLeft : SqlFunction.PadRight,
                                Value(target, scope), Value(args[0], scope),
                                args.Count == 2 ? CharValue(args[1], scope) : AddParameter(" "));
                        case "Insert" when args.Count == 2:
                            return Function(SqlFunction.Insert, Value(target, scope), Value(args[0], scope), Value(args[1], scope));
                        case "Remove" when args.Count == 1:
                            return Function(SqlFunction.Remove, Value(target, scope), Value(args[0], scope));
                        case "Remove" when args.Count == 2:
                            return Function(SqlFunction.Remove, Value(target, scope), Value(args[0], scope), Value(args[1], scope));
                    }
                }
            }

            if (method.DeclaringType == typeof(DateTime) && call.Object is not null && args.Count == 1)
            {
                SqlFunction? add = name switch
                {
                    "AddYears" => SqlFunction.AddYears,
                    "AddMonths" => SqlFunction.AddMonths,
                    "AddDays" => SqlFunction.AddDays,
                    "AddHours" => SqlFunction.AddHours,
                    "AddMinutes" => SqlFunction.AddMinutes,
                    "AddSeconds" => SqlFunction.AddSeconds,
                    "AddMilliseconds" => SqlFunction.AddMilliseconds,
                    _ => null,
                };

                if (add is not null)
                    return Function(add.Value, Value(call.Object, scope), Value(args[0], scope));
            }

            if (method.DeclaringType == typeof(Math) || method.DeclaringType == typeof(decimal))
            {
                switch (name)
                {
                    case "Abs" when args.Count == 1:
                        return Function(SqlFunction.Abs, Value(args[0], scope));
                    case "Round" when args.Count == 1:
                        return Function(SqlFunction.Round, Value(args[0], scope), "0");
                    case "Round" when args.Count == 2 && args[1].Type == typeof(int):
                        return Function(SqlFunction.Round, Value(args[0], scope), Value(args[1], scope));
                    case "Floor" when args.Count == 1:
                        return Function(SqlFunction.Floor, Value(args[0], scope));
                    case "Ceiling" when args.Count == 1:
                        return Function(SqlFunction.Ceiling, Value(args[0], scope));
                    case "Sqrt" when args.Count == 1:
                        return Function(SqlFunction.Sqrt, Value(args[0], scope));
                    case "Pow" when args.Count == 2:
                        return Function(SqlFunction.Power, Value(args[0], scope), Value(args[1], scope));
                    case "Sign" when args.Count == 1:
                        return Function(SqlFunction.Sign, Value(args[0], scope));
                    case "Max" when args.Count == 2:
                    case "Min" when args.Count == 2:
                    {
                        var a = Value(args[0], scope);
                        var b = Value(args[1], scope);
                        return "CASE WHEN " + a + (name == "Max" ? " >= " : " <= ") + b + " THEN " + a + " ELSE " + b + " END";
                    }
                }
            }

            if (method.DeclaringType == typeof(Math))
            {
                SqlFunction? single = name switch
                {
                    "Log10" => SqlFunction.Log10,
                    "Exp" => SqlFunction.Exp,
                    "Sin" => SqlFunction.Sin,
                    "Cos" => SqlFunction.Cos,
                    "Tan" => SqlFunction.Tan,
                    "Asin" => SqlFunction.Asin,
                    "Acos" => SqlFunction.Acos,
                    "Atan" => SqlFunction.Atan,
                    _ => null,
                };

                if (single is not null && args.Count == 1)
                    return Function(single.Value, Value(args[0], scope));

                if (name == "Log" && args.Count == 1)
                    return Function(SqlFunction.Log, Value(args[0], scope));

                // Math.Log(x, newBase) = ln(x) / ln(newBase)
                if (name == "Log" && args.Count == 2)
                    return "(" + Function(SqlFunction.Log, Value(args[0], scope)) + " / " + Function(SqlFunction.Log, Value(args[1], scope)) + ")";

                if (name == "Atan2" && args.Count == 2)
                    return Function(SqlFunction.Atan2, Value(args[0], scope), Value(args[1], scope));
            }

            if ((method.DeclaringType == typeof(Math) || method.DeclaringType == typeof(decimal)) && name == "Truncate" && args.Count == 1)
                return Function(SqlFunction.Truncate, Value(args[0], scope));

            // SqlMethods.DateDiffDay(start, end) and the other units
            if (method.DeclaringType == typeof(SqlMethods) && name.StartsWith("DateDiff", StringComparison.Ordinal) && args.Count == 2)
            {
                SqlFunction? diff = name switch
                {
                    "DateDiffYear" => SqlFunction.DateDiffYear,
                    "DateDiffMonth" => SqlFunction.DateDiffMonth,
                    "DateDiffDay" => SqlFunction.DateDiffDay,
                    "DateDiffHour" => SqlFunction.DateDiffHour,
                    "DateDiffMinute" => SqlFunction.DateDiffMinute,
                    "DateDiffSecond" => SqlFunction.DateDiffSecond,
                    "DateDiffMillisecond" => SqlFunction.DateDiffMillisecond,
                    "DateDiffMicrosecond" => SqlFunction.DateDiffMicrosecond,
                    "DateDiffNanosecond" => SqlFunction.DateDiffNanosecond,
                    _ => null,
                };

                if (diff is not null)
                    return Function(diff.Value, Value(args[0], scope), Value(args[1], scope));
            }

            // Convert.ToInt32(x) and the like: a CAST, as LINQ to SQL's CONVERT.
            if (method.DeclaringType == typeof(Convert) && args.Count == 1)
            {
                if (name == "ToString")
                    return args[0].Type == typeof(string) ? Value(args[0], scope) : Function(SqlFunction.ToText, Value(args[0], scope));

                var sqlType = name switch
                {
                    "ToBoolean" => "BIT",
                    "ToByte" => "TINYINT",
                    "ToInt16" => "SMALLINT",
                    "ToInt32" => "INT",
                    "ToInt64" => "BIGINT",
                    "ToDecimal" => "DECIMAL(29, 4)",
                    "ToDouble" => "FLOAT",
                    "ToSingle" => "REAL",
                    "ToDateTime" => "DATETIME",
                    _ => null,
                };

                if (sqlType is not null)
                    return Function(SqlFunction.Cast, Value(args[0], scope), sqlType);
            }

            // x.ToString(): the value as text.
            if (name == "ToString" && args.Count == 0 && call.Object is not null)
                return call.Object.Type == typeof(string) ? Value(call.Object, scope) : Function(SqlFunction.ToText, Value(call.Object, scope));

            // x.Nullable.GetValueOrDefault() / GetValueOrDefault(fallback)
            if (name == "GetValueOrDefault" && call.Object is not null && Nullable.GetUnderlyingType(call.Object.Type) is { } underlying)
            {
                var fallback = args.Count == 1 ? Value(args[0], scope) : AddParameter(Activator.CreateInstance(underlying));
                return "COALESCE(" + Value(call.Object, scope) + ", " + fallback + ")";
            }

            if (IsBool(call.Type))
            {
                var condition = CallCondition(call, scope);
                if (condition is not null)
                    return "CASE WHEN " + condition + " THEN 1 ELSE 0 END";
            }

            throw Unsupported(call);
        }

        /// <summary>
        /// A conversion. Most need nothing in SQL; between integer and
        /// floating-point types the value is CAST, so arithmetic is done as
        /// .NET would do it.
        /// </summary>
        /// <param name="sql">The value's SQL.</param>
        /// <param name="from">The type converted from.</param>
        /// <param name="to">The type converted to.</param>
        private static string Cast(string sql, Type from, Type to)
        {
            var source = Nullable.GetUnderlyingType(from) ?? from;
            var target = Nullable.GetUnderlyingType(to) ?? to;

            if (source.IsEnum) source = Enum.GetUnderlyingType(source);
            if (target.IsEnum) target = Enum.GetUnderlyingType(target);

            if (source == target || target == typeof(object))
                return sql;

            if ((target == typeof(double) || target == typeof(float)) && IsNumeric(source) && source != typeof(double) && source != typeof(float))
                return "CAST(" + sql + " AS FLOAT)";

            if (IsIntegral(target) && (source == typeof(double) || source == typeof(float) || source == typeof(decimal)))
                return "CAST(" + sql + (target == typeof(long) ? " AS BIGINT)" : " AS INT)");

            return sql;
        }

        /// <summary>
        /// True for DateTime.Now, DateTime.UtcNow and DateTime.Today, which
        /// a query reads from the database server's clock, as in LINQ to SQL.
        /// </summary>
        /// <param name="member">The member access.</param>
        private static bool IsServerClock(MemberExpression member) =>
            member.Expression is null && member.Member.DeclaringType == typeof(DateTime) &&
            member.Member.Name is "Now" or "UtcNow" or "Today";

        /// <summary>
        /// True if an expression reads the database server's clock (see
        /// <see cref="IsServerClock"/>) - outside any nested lambda - so it is
        /// translated rather than evaluated on the client.
        /// </summary>
        /// <param name="e">The expression.</param>
        private static bool UsesServerClock(Expression e)
        {
            var finder = new ServerClockFinder();
            finder.Visit(e);
            return finder.Found;
        }

        /// <summary>Finds a read of the server clock in an expression, not looking inside nested lambdas.</summary>
        private sealed class ServerClockFinder : ExpressionVisitor
        {
            /// <summary>True once one has been found.</summary>
            internal bool Found { get; private set; }

            /// <inheritdoc/>
            protected override Expression VisitMember(MemberExpression node)
            {
                if (IsServerClock(node))
                    Found = true;

                return base.VisitMember(node);
            }

            /// <inheritdoc/>
            protected override Expression VisitLambda<T>(Expression<T> node) => node;
        }

        /// <summary>True for a - b of two dates (DateTime or DateTime?), a TimeSpan held in SQL as milliseconds.</summary>
        /// <param name="e">The expression.</param>
        private static bool IsDateDifference(Expression e) =>
            e is BinaryExpression { NodeType: ExpressionType.Subtract or ExpressionType.SubtractChecked } binary &&
            (Nullable.GetUnderlyingType(binary.Left.Type) ?? binary.Left.Type) == typeof(DateTime) &&
            (Nullable.GetUnderlyingType(binary.Right.Type) ?? binary.Right.Type) == typeof(DateTime);

        /// <summary>A char argument as a one-character string, as SQL has no char type.</summary>
        /// <param name="e">The char expression.</param>
        /// <param name="scope">The query it is used in.</param>
        private string CharValue(Expression e, QueryModel scope)
        {
            if (!HasFreeParameters(e))
                return AddParameter(Evaluate(e)?.ToString());

            return Value(e, scope);
        }

        // ---- subqueries --------------------------------------------------------------------

        /// <summary>
        /// Any, All, Count, LongCount, Sum, Min, Max or Average over a
        /// collection navigation property or another query, as a correlated
        /// subquery: EXISTS (...) / NOT EXISTS (...) for Any and All (a
        /// condition), (SELECT COUNT(*) ...) and the like for the others (a
        /// value). Null if the call is not one of these over such a sequence.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <param name="scope">The query it is used in.</param>
        private string? Subquery(MethodCallExpression call, QueryModel scope)
        {
            var name = call.Method.Name;
            var args = call.Arguments;

            if (name is not ("Any" or "All" or "Count" or "LongCount" or "Sum" or "Min" or "Max" or "Average") || args.Count > 2)
                return null;

            var sub = TranslateCollection(args[0], scope);
            if (sub is null)
                return null;

            if (sub.LeftJoin)
                throw new NotSupportedException("DefaultIfEmpty is supported in a join (from x in g.DefaultIfEmpty()), not inside an aggregate.");

            var lambda = args.Count == 2 ? Lambda(args[1]) : null;
            _subqueryCount++;

            switch (name)
            {
                case "Any":
                    if (lambda is not null)
                        sub = Where(sub, lambda, name);
                    return "EXISTS (" + SelectStatement(sub, "1 AS [c0]", false, includeOrdering: sub.IsPaged) + ")";

                case "All":
                    if (lambda is null)
                        return null;
                    if (sub.IsPaged)
                        throw new NotSupportedException("All over a sequence with Skip or Take is not supported inside a query.");
                    AddCondition(sub, Expression.Not(Substitute(lambda, sub.Body)));
                    return "NOT EXISTS (" + SelectStatement(sub, "1 AS [c0]", false, includeOrdering: sub.IsPaged) + ")";

                case "Count":
                case "LongCount":
                    if (lambda is not null)
                        sub = Where(sub, lambda, name);

                    if (sub.IsPaged || sub.Distinct)
                    {
                        // DISTINCT counts distinct rows of what the sequence selects, not of a constant.
                        string selectList = "1 AS [c0]";
                        if (sub.Distinct)
                        {
                            selectList = sub.Body is ParameterExpression row && sub.Find(row) is { } rowSource
                                ? rowSource.Alias + ".*"
                                : Value(sub.Body, sub) + " AS [v]";
                        }

                        return "(SELECT COUNT(*) FROM (" + SelectStatement(sub, selectList, sub.Distinct, includeOrdering: sub.IsPaged) + ") AS " + NextDerivedAlias() + ")";
                    }

                    return "(" + SelectStatement(sub, "COUNT(*)", false, includeOrdering: false) + ")";

                default:
                {
                    if (sub.IsPaged || sub.Distinct)
                        throw new NotSupportedException($"{name} over a sequence with Skip, Take or Distinct is not supported inside a query.");

                    var value = lambda is null ? sub.Body : Substitute(lambda, sub.Body);

                    int subqueriesBefore = _subqueryCount;
                    var operand = Value(value, sub);

                    // SQL Server cannot aggregate an expression that contains a subquery; aggregate a derived table of it instead.
                    if (_subqueryCount != subqueriesBefore)
                    {
                        var alias = NextDerivedAlias();
                        return "(SELECT " + AggregateSql(name, alias + ".[v]", value.Type) + " FROM (" +
                               SelectStatement(sub, operand + " AS [v]", false, includeOrdering: false) + ") AS " + alias + ")";
                    }

                    return "(" + SelectStatement(sub, AggregateSql(name, operand, value.Type), false, includeOrdering: false) + ")";
                }
            }
        }

        // ---- helpers -----------------------------------------------------------------------

        /// <summary>A new alias for a derived table, unique within the statement.</summary>
        private string NextDerivedAlias()
        {
            var alias = "[q" + _aliasCount.ToString(CultureInfo.InvariantCulture) + "]";
            _aliasCount++;
            return alias;
        }

        /// <summary>
        /// Adds a parameter for a value and returns its name; null is written
        /// as NULL. An equal value already sent is reused, so the same
        /// expression always reads the same - which GROUP BY needs, as SQL
        /// Server matches the SELECT list against it by text.
        /// </summary>
        /// <param name="value">The value.</param>
        private string AddParameter(object? value)
        {
            if (value is null)
                return "NULL";

            var converted = ValueConverter.ToParameterValue(value);
            foreach (var existing in _parameters)
            {
                if (existing.Value is not null && existing.Value.GetType() == converted.GetType() && existing.Value.Equals(converted))
                    return existing.Key;
            }

            var name = "@p" + _parameters.Count.ToString(CultureInfo.InvariantCulture);
            _parameters.Add(new KeyValuePair<string, object?>(name, converted));
            return name;
        }

        // ---- group aggregates --------------------------------------------------------------

        /// <summary>
        /// An aggregate over a group of a grouped query - g.Count(),
        /// g.Count(x =&gt; ...), g.Sum(x =&gt; x.Qty), g.Max(...), g.Any(...),
        /// g.All(...), also after g.Where(...), g.Select(...) and Distinct() -
        /// as a SQL aggregate of the GROUP BY. Conditions become
        /// CASE WHEN ... inside it. Null if the call is not one.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <param name="scope">The grouped query.</param>
        /// <param name="isCondition">True for Any and All, which give a condition rather than a value.</param>
        private string? GroupAggregate(MethodCallExpression call, QueryModel scope, out bool isCondition)
        {
            isCondition = false;

            var group = scope.GroupParameter;
            if (group is null || !IsGroupAggregate(call, group))
                return null;

            // The Where / Select / Distinct steps between the group and the aggregate, first to last.
            var steps = new List<MethodCallExpression>();
            var source = StripConvert(call.Arguments[0]);
            while (source is MethodCallExpression step && step.Method.DeclaringType == typeof(Enumerable) &&
                   step.Method.Name is "Where" or "Select" or "Distinct")
            {
                steps.Insert(0, step);
                source = StripConvert(step.Arguments[0]);
            }

            var element = scope.GroupElement!;
            var conditions = new List<Expression>();
            bool distinct = false;

            foreach (var step in steps)
            {
                if (distinct)
                    throw new NotSupportedException("Only the aggregate itself can follow Distinct on a group.");

                switch (step.Method.Name)
                {
                    case "Where":
                    {
                        var predicate = Lambda(step.Arguments[1]);
                        if (predicate.Parameters.Count != 1) throw Unsupported(step);
                        conditions.Add(Substitute(predicate, element));
                        break;
                    }

                    case "Select":
                    {
                        var selector = Lambda(step.Arguments[1]);
                        if (selector.Parameters.Count != 1) throw Unsupported(step);
                        element = Substitute(selector, element);
                        break;
                    }

                    default:
                        distinct = true;
                        break;
                }
            }

            var name = call.Method.Name;
            var lambda = call.Arguments.Count == 2 ? Lambda(call.Arguments[1]) : null;

            string? Filter() => conditions.Count == 0
                ? null
                : Condition(conditions.Aggregate((a, b) => Expression.AndAlso(a, b)), scope);

            string ElementValue(Expression e) => IsEntity(e.Type) ? KeyValue(e, scope) : Value(e, scope);

            switch (name)
            {
                case "Count":
                case "LongCount":
                {
                    if (lambda is not null)
                        conditions.Add(Substitute(lambda, element));

                    var filter = Filter();
                    if (distinct)
                    {
                        var value = ElementValue(element);
                        return "COUNT(DISTINCT " + (filter is null ? value : "CASE WHEN " + filter + " THEN " + value + " END") + ")";
                    }

                    return filter is null ? "COUNT(*)" : "COUNT(CASE WHEN " + filter + " THEN 1 END)";
                }

                case "Any":
                {
                    if (lambda is not null)
                        conditions.Add(Substitute(lambda, element));

                    isCondition = true;
                    var filter = Filter();
                    return filter is null ? "COUNT(*) > 0" : "COUNT(CASE WHEN " + filter + " THEN 1 END) > 0";
                }

                case "All":
                {
                    if (lambda is null)
                        return null;

                    isCondition = true;
                    var filter = Filter();
                    var test = Condition(Substitute(lambda, element), scope);
                    return "COUNT(CASE WHEN " + (filter is null ? "" : filter + " AND ") + "NOT (" + test + ") THEN 1 END) = 0";
                }

                default:
                {
                    if (distinct)
                        throw new NotSupportedException($"{name} after Distinct on a group is not supported.");

                    var value = lambda is null ? element : Substitute(lambda, element);

                    int subqueriesBefore = _subqueryCount;
                    var operand = Value(value, scope);
                    if (_subqueryCount != subqueriesBefore)
                        throw new NotSupportedException(
                            $"{name} of a group over a value that needs a subquery is not supported (SQL Server cannot aggregate a subquery).");

                    var filter = Filter();
                    if (filter is not null)
                        operand = "CASE WHEN " + filter + " THEN " + operand + " END";

                    return AggregateSql(name, operand, value.Type);
                }
            }
        }

        /// <summary>A database function, in the context's SQL dialect.</summary>
        /// <param name="function">The function.</param>
        /// <param name="arguments">Its arguments' SQL.</param>
        private string Function(SqlFunction function, params string[] arguments) =>
            _context.FormatFunctionSql(function, arguments);

        /// <summary>Escapes LIKE's wildcards (and the escape character) in a search text.</summary>
        /// <param name="text">The text.</param>
        private static string EscapeLike(string text) =>
            text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

        /// <summary>True for bool and bool?.</summary>
        /// <param name="type">The type.</param>
        private static bool IsBool(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);

        /// <summary>True for an entity type.</summary>
        /// <param name="type">The type.</param>
        private static bool IsEntity(Type type) => typeof(BaseEntity).IsAssignableFrom(type);

        /// <summary>True for a numeric type or its Nullable.</summary>
        /// <param name="type">The type.</param>
        private static bool IsNumeric(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return IsIntegral(type) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);
        }

        /// <summary>True for an integer type.</summary>
        /// <param name="type">The type.</param>
        private static bool IsIntegral(Type type) =>
            type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) ||
            type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);

        // ---- projection --------------------------------------------------------------------

        /// <summary>
        /// Rewrites a projection into a function of the row's value columns
        /// and entities: each column it reads (also through navigation
        /// properties) and each aggregate over a collection becomes a value
        /// column, and each row it uses as a whole - a source, or the entity
        /// a navigation property refers to - becomes an entity.
        /// </summary>
        private sealed class ProjectionRewriter : ExpressionVisitor
        {
            private readonly QueryTranslator _translator;
            private readonly QueryModel _model;
            private readonly ParameterExpression _values;
            private readonly ParameterExpression _entities;
            private readonly bool _allInSql;
            private readonly Dictionary<string, int> _columnIndex = new();
            private HashSet<string>? _groupKeys;

            /// <summary>Creates a rewriter.</summary>
            /// <param name="translator">The translator writing the statement.</param>
            /// <param name="model">The query.</param>
            /// <param name="values">The parameter for the row's value columns.</param>
            /// <param name="entities">The parameter for the row's entities.</param>
            /// <param name="allInSql">
            /// True for SELECT DISTINCT: every value must then be computed in SQL,
            /// since rows are made distinct there - nothing can be left to run in memory.
            /// </param>
            internal ProjectionRewriter(QueryTranslator translator, QueryModel model, ParameterExpression values, ParameterExpression entities, bool allInSql)
            {
                _translator = translator;
                _model = model;
                _values = values;
                _entities = entities;
                _allInSql = allInSql;
            }

            /// <inheritdoc/>
            public override Expression? Visit(Expression? node)
            {
                // In a grouped query, a computed part of the key (x.Name.Length, x.Rank ?? 0)
                // is read as the very expression the GROUP BY holds.
                if (_model.IsGrouped && node is not null &&
                    node is not NewExpression && node is not MemberInitExpression && node is not ParameterExpression &&
                    !IsEntity(node.Type) && HasFreeParameters(node))
                {
                    _groupKeys ??= new HashSet<string>(_translator.GroupKeySql(_model));

                    string? sql = null;
                    try
                    {
                        sql = _translator.Value(node, _model);
                    }
                    catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException)
                    {
                    }

                    if (sql is not null && _groupKeys.Contains(sql))
                        return Read(sql, node.Type, node.ToString());
                }

                // With DISTINCT, each value that depends on the row is computed in SQL as a
                // whole; only object construction and whole entities stay outside it.
                if (_allInSql && node is not null &&
                    node is not NewExpression && node is not MemberInitExpression && node is not ParameterExpression &&
                    !IsEntity(node.Type) && HasFreeParameters(node))
                {
                    if (TryRead(node, out var read))
                        return read;

                    throw new NotSupportedException(
                        $"Distinct needs every value of the projection to be computed in SQL, and '{node}' cannot be. " +
                        "Call AsEnumerable() before Select and Distinct to do it in memory.");
                }

                return base.Visit(node);
            }

            /// <summary>The SQL of each value column, in SELECT order.</summary>
            internal List<string> Columns { get; } = new();

            /// <summary>The sources read as whole entities.</summary>
            internal HashSet<int> EntitySources { get; } = new();

            /// <inheritdoc/>
            protected override Expression VisitMember(MemberExpression node)
            {
                var column = _translator.TryColumn(node, _model);
                if (column is not null)
                {
                    RequireGroupKey(column, node);
                    return Read(column, node.Type, node.ToString());
                }

                // o.Parent: the entity, read through the join.
                if (IsEntity(node.Type) && _translator.ResolveSource(node, _model) is { } row && ReferenceEquals(row.Owner, _model))
                    return Entity(row.Source, node.Type);

                // x.Children.Count: a subquery rather than a query per row.
                if (node.Member.Name == "Count" && node.Expression is not null &&
                    node.Expression.Type.IsGenericType && node.Expression.Type.GetGenericTypeDefinition() == typeof(EntitySet<>) &&
                    TryRead(node, out var count))
                    return count;

                return base.VisitMember(node);
            }

            /// <inheritdoc/>
            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                // x.Children.Any(), .Count(), .Sum(...): a subquery rather than a query per row.
                if ((node.Method.DeclaringType == typeof(Enumerable) || node.Method.DeclaringType == typeof(Queryable)) &&
                    node.Method.Name is "Any" or "All" or "Count" or "LongCount" or "Sum" or "Min" or "Max" or "Average" &&
                    HasFreeParameters(node) &&
                    TryRead(node, out var read))
                    return read;

                // A scalar database function of the context: called in SQL rather than once per row.
                if (DataContext.ScalarFunctionName(node.Method) is not null && HasFreeParameters(node) &&
                    TryRead(node, out var functionValue))
                    return functionValue;

                return base.VisitMethodCall(node);
            }

            /// <inheritdoc/>
            protected override Expression VisitUnary(UnaryExpression node)
            {
                // (decimal?)o.Total: read the column as the nullable type, so that a
                // LEFT OUTER JOIN's missing row reads as null rather than failing.
                if (node.NodeType == ExpressionType.Convert && Nullable.GetUnderlyingType(node.Type) == node.Operand.Type &&
                    _translator.TryColumn(node.Operand, _model) is { } column)
                {
                    RequireGroupKey(column, node);
                    return Read(column, node.Type, node.ToString());
                }

                return base.VisitUnary(node);
            }

            /// <inheritdoc/>
            protected override Expression VisitParameter(ParameterExpression node)
            {
                var source = _model.Find(node);
                if (source is not null)
                {
                    var derived = source.Derived;
                    if (derived is null || derived.Shape == DerivedShape.Entity)
                        return Entity(source, node.Type);

                    if (derived.Shape == DerivedShape.Scalar)
                        return Read(source.Alias + ".[v]", node.Type, node.ToString());

                    return Rebuild(source, derived);
                }

                if (FindGroupJoin(node, _model) is { } groupJoin)
                    return JoinedItems(node, groupJoin);

                if (node == _model.GroupParameter)
                    throw new NotSupportedException("A grouped query's projection can use the group's Key and aggregates over it.");

                return node;
            }

            /// <summary>
            /// The object a row of a derived table stands for, built again from its
            /// member columns with the same constructor or initialiser.
            /// </summary>
            /// <param name="source">The derived table's source.</param>
            /// <param name="derived">The derived table.</param>
            private Expression Rebuild(QuerySource source, DerivedTable derived)
            {
                string Column(int i) => source.Alias + ".[m" + i.ToString(CultureInfo.InvariantCulture) + "]";

                if (derived.Template is NewExpression created)
                {
                    var arguments = created.Arguments.Select((a, i) => Read(Column(i), a.Type, derived.Members[i])).ToList();
                    return Expression.New(created.Constructor!, arguments, created.Members!);
                }

                var init = (MemberInitExpression)derived.Template!;
                var bindings = init.Bindings.Cast<MemberAssignment>().Select((b, i) =>
                {
                    var type = b.Member is PropertyInfo property ? property.PropertyType : ((FieldInfo)b.Member).FieldType;
                    return (MemberBinding)Expression.Bind(b.Member, Read(Column(i), type, b.Member.Name));
                });

                return Expression.MemberInit(init.NewExpression, bindings);
            }

            /// <summary>
            /// The rows of a join ... into collection, when the collection itself is
            /// part of the result: read with a query per row (see QueryTranslator.JoinedItems).
            /// </summary>
            /// <param name="node">The collection's parameter.</param>
            /// <param name="groupJoin">The GroupJoin.</param>
            private Expression JoinedItems(ParameterExpression node, GroupJoinInfo groupJoin)
            {
                if (HasFreeParameters(groupJoin.Inner) || Evaluate(groupJoin.Inner) is not IQueryable inner)
                    throw new NotSupportedException("The inner sequence of a join ... into used as a collection must be a query that does not depend on the outer row.");

                var innerType = ElementTypeOf(node.Type)!;
                var key = Visit(groupJoin.OuterKey)!;

                return Expression.Call(
                    JoinedItemsMethod.MakeGenericMethod(innerType),
                    Expression.Constant(inner, typeof(IQueryable<>).MakeGenericType(innerType)),
                    Expression.Constant(groupJoin.InnerKey, typeof(LambdaExpression)),
                    Expression.Convert(key, typeof(object)));
            }

            /// <summary>
            /// In a grouped query, a column outside an aggregate must be part of
            /// the grouping key, as SQL requires.
            /// </summary>
            /// <param name="column">The column's SQL.</param>
            /// <param name="node">The expression, for the error message.</param>
            private void RequireGroupKey(string column, Expression node)
            {
                if (!_model.IsGrouped)
                    return;

                _groupKeys ??= new HashSet<string>(_translator.GroupKeySql(_model));
                if (!_groupKeys.Contains(column))
                    throw new NotSupportedException(
                        $"In a grouped query, '{node}' must be part of the group's Key or inside an aggregate (Count, Sum, ...).");
            }

            /// <summary>Reads an entity of the row.</summary>
            /// <param name="source">The source.</param>
            /// <param name="type">The type the expression expects.</param>
            private Expression Entity(QuerySource source, Type type)
            {
                if (_model.IsGrouped)
                    throw new NotSupportedException(
                        "A grouped query's projection can use the group's Key and aggregates, not whole entities. " +
                        "Select g.Key and aggregates, or group in memory with AsEnumerable().");

                int index = _model.Sources.IndexOf(source);
                EntitySources.Add(index);
                return Expression.Convert(Expression.ArrayIndex(_entities, Expression.Constant(index)), type);
            }

            /// <summary>
            /// Reads an expression as a value column, if Serios can translate it;
            /// otherwise it is left to run in memory.
            /// </summary>
            /// <param name="node">The expression.</param>
            /// <param name="read">The expression that reads the column.</param>
            private bool TryRead(Expression node, out Expression read)
            {
                // A failed attempt may already have added parameters and joins; they are taken back.
                int parameters = _translator._parameters.Count;
                int sources = _model.Sources.Count;

                string sql;
                try
                {
                    sql = _translator.Value(node, _model);
                }
                catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException)
                {
                    _translator._parameters.RemoveRange(parameters, _translator._parameters.Count - parameters);

                    var added = _model.Sources.Skip(sources).ToList();
                    _model.Sources.RemoveRange(sources, _model.Sources.Count - sources);
                    foreach (var join in _model.ReferenceJoins.Where(j => added.Contains(j.Value)).ToList())
                        _model.ReferenceJoins.Remove(join.Key);

                    read = node;
                    return false;
                }

                read = Read(sql, node.Type, node.ToString());
                return true;
            }

            /// <summary>The expression that reads a value column, adding the column if it is new.</summary>
            /// <param name="sql">The column's SQL.</param>
            /// <param name="type">The type to read it as.</param>
            /// <param name="description">What the column stands for, for an error message.</param>
            private Expression Read(string sql, Type type, string description)
            {
                if (!_columnIndex.TryGetValue(sql, out int index))
                {
                    index = Columns.Count;
                    Columns.Add(sql);
                    _columnIndex[sql] = index;
                }

                return Expression.Call(
                    ColumnValueMethod.MakeGenericMethod(type),
                    _values,
                    Expression.Constant(index),
                    Expression.Constant(description));
            }
        }
    }
}
