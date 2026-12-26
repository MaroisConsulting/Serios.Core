using System.Linq.Expressions;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// Says which related entities are loaded together with the entities a
    /// query returns, instead of on first access - LINQ to SQL's
    /// DataLoadOptions. Assign it to <see cref="DataContext.LoadOptions"/>
    /// before the first query; it cannot be changed afterwards.
    /// <code>
    /// var options = new DataLoadOptions();
    /// options.LoadWith&lt;Parent&gt;(p =&gt; p.Children);      // a collection
    /// options.LoadWith&lt;Child&gt;(c =&gt; c.Owner);          // a reference
    /// options.AssociateWith&lt;Parent&gt;(p =&gt; p.Children.Where(c =&gt; c.Active));
    /// dc.LoadOptions = options;
    /// </code>
    /// </summary>
    public sealed class DataLoadOptions
    {
        private readonly List<(Type EntityType, PropertyInfo Member, Type RelatedType)> _loadWith = new();
        private readonly Dictionary<(Type EntityType, string Member), IReadOnlyList<(string Method, LambdaExpression Lambda)>> _associateWith = new();
        private bool _frozen;

        /// <summary>
        /// Loads a navigation property - a [ForeignKey] reference or an
        /// EntitySet&lt;T&gt; collection - whenever an entity of type
        /// <typeparamref name="T"/> is loaded.
        /// </summary>
        /// <typeparam name="T">The entity type that owns the navigation property.</typeparam>
        /// <param name="expression">The navigation property: <c>p =&gt; p.Children</c>.</param>
        /// <exception cref="InvalidOperationException">
        /// The expression is not a navigation property of <typeparamref name="T"/>, the options
        /// are already in use, or the rule would make the loading go round in a cycle.
        /// </exception>
        public void LoadWith<T>(Expression<Func<T, object?>> expression) => LoadWith((LambdaExpression)expression);

        /// <summary>
        /// Loads a navigation property whenever an entity of the lambda
        /// parameter's type is loaded. See <see cref="LoadWith{T}(Expression{Func{T, object}})"/>.
        /// </summary>
        /// <param name="expression">The navigation property: <c>p =&gt; p.Children</c>.</param>
        public void LoadWith(LambdaExpression expression)
        {
            ThrowIfFrozen();
            if (expression is null) throw new ArgumentNullException(nameof(expression));

            var (entityType, member) = GetNavigation(expression);
            var relatedType = RelatedType(member);

            if (_loadWith.Any(rule => rule.EntityType == entityType && rule.Member.Name == member.Name))
                return;

            if (Reaches(relatedType, entityType))
                throw new InvalidOperationException(
                    $"LoadWith {entityType.Name}.{member.Name} would make loading go round in a cycle. Cycles are not allowed in LoadWith rules.");

            _loadWith.Add((entityType, member, relatedType));
        }

        /// <summary>
        /// Filters and/or orders an EntitySet&lt;T&gt; collection whenever it
        /// is loaded through <see cref="LoadWith{T}(Expression{Func{T, object}})"/>:
        /// <c>p =&gt; p.Children.Where(c =&gt; c.Active).OrderBy(c =&gt; c.Name)</c>.
        /// Where, OrderBy, OrderByDescending, ThenBy and ThenByDescending can
        /// be used; their conditions and keys follow the same rules as a query's.
        /// </summary>
        /// <typeparam name="T">The entity type that owns the collection.</typeparam>
        /// <param name="expression">The collection with the operators applied to it.</param>
        /// <exception cref="InvalidOperationException">
        /// The expression is not a filter or ordering of a collection of <typeparamref name="T"/>,
        /// or the options are already in use.
        /// </exception>
        public void AssociateWith<T>(Expression<Func<T, object?>> expression) => AssociateWith((LambdaExpression)expression);

        /// <summary>
        /// Filters and/or orders a collection whenever it is loaded through
        /// LoadWith. See <see cref="AssociateWith{T}(Expression{Func{T, object}})"/>.
        /// </summary>
        /// <param name="expression">The collection with the operators applied to it.</param>
        public void AssociateWith(LambdaExpression expression)
        {
            ThrowIfFrozen();
            if (expression is null) throw new ArgumentNullException(nameof(expression));
            if (expression.Parameters.Count != 1) throw NotOfTheForm();

            var parameter = expression.Parameters[0];
            var operators = new List<(string Method, LambdaExpression Lambda)>();

            var current = StripConvert(expression.Body);
            while (current is MethodCallExpression call &&
                   call.Method.DeclaringType == typeof(Enumerable) &&
                   call.Arguments.Count == 2 &&
                   IsAllowedOperator(call.Method.Name))
            {
                var lambda = StripQuote(call.Arguments[1]) as LambdaExpression;
                if (lambda is null || lambda.Parameters.Count != 1)
                    throw new InvalidOperationException($"AssociateWith supports {call.Method.Name} with a simple lambda only.");

                operators.Insert(0, (call.Method.Name, lambda));
                current = StripConvert(call.Arguments[0]);
            }

            if (current is not MemberExpression { Member: PropertyInfo member } navigation ||
                !ReferenceEquals(navigation.Expression, parameter) ||
                !IsCollection(member))
                throw new InvalidOperationException(
                    "AssociateWith needs a collection (EntitySet<T>) property of the parameter, with Where and/or OrderBy applied: " +
                    "p => p.Children.Where(c => ...).");

            if (operators.Count == 0)
                throw new InvalidOperationException("AssociateWith needs at least one Where, OrderBy or ThenBy applied to the collection.");

            _associateWith[(parameter.Type, member.Name)] = operators;
        }

        /// <summary>True if there is nothing to load.</summary>
        internal bool IsEmpty => _loadWith.Count == 0;

        /// <summary>The LoadWith rules, in the order they were added.</summary>
        internal IReadOnlyList<(Type EntityType, PropertyInfo Member, Type RelatedType)> Rules => _loadWith;

        /// <summary>
        /// The operators AssociateWith gave a collection, or null. Rules given
        /// for a base class apply to its derived classes.
        /// </summary>
        /// <param name="entityType">The entity type that owns the collection.</param>
        /// <param name="member">The collection property's name.</param>
        internal IReadOnlyList<(string Method, LambdaExpression Lambda)>? GetAssociation(Type entityType, string member)
        {
            for (Type? type = entityType; type is not null && type != typeof(object); type = type.BaseType)
            {
                if (_associateWith.TryGetValue((type, member), out var operators))
                    return operators;
            }

            return null;
        }

        /// <summary>Stops further changes; called when the options are assigned to a context.</summary>
        internal void Freeze() => _frozen = true;

        /// <summary>Throws if the options are in use.</summary>
        private void ThrowIfFrozen()
        {
            if (_frozen)
                throw new InvalidOperationException("Data load options cannot be modified once they have been assigned to a DataContext.");
        }

        /// <summary>
        /// The entity type and navigation property a LoadWith lambda names,
        /// checking that it is <c>p =&gt; p.Member</c> with Member a [ForeignKey]
        /// reference or an EntitySet&lt;T&gt; collection.
        /// </summary>
        /// <param name="expression">The lambda.</param>
        private static (Type EntityType, PropertyInfo Member) GetNavigation(LambdaExpression expression)
        {
            if (expression.Parameters.Count != 1)
                throw NotOfTheForm();

            var parameter = expression.Parameters[0];
            var body = StripConvert(expression.Body);

            if (body is not MemberExpression { Member: PropertyInfo member } navigation || !ReferenceEquals(navigation.Expression, parameter))
                throw NotOfTheForm();

            var meta = EntityMetadata.For(parameter.Type);
            bool isReference = meta.ForeignKeys.Any(fk => fk.Navigation.Name == member.Name) ||
                               meta.ReverseReferences.Any(r => r.Navigation.Name == member.Name);
            bool isCollection = meta.Collections.Any(c => c.Property.Name == member.Name);

            if (!isReference && !isCollection)
                throw new InvalidOperationException(
                    $"{parameter.Type.Name}.{member.Name} is not a relationship: LoadWith needs a navigation property marked " +
                    "[ForeignKey], or an EntitySet<T> collection.");

            return (parameter.Type, member);
        }

        /// <summary>The entity type a navigation property leads to.</summary>
        /// <param name="member">The navigation property.</param>
        private static Type RelatedType(PropertyInfo member) =>
            IsCollection(member) ? member.PropertyType.GetGenericArguments()[0] : member.PropertyType;

        /// <summary>True if a property is an EntitySet&lt;T&gt; collection.</summary>
        /// <param name="member">The property.</param>
        private static bool IsCollection(PropertyInfo member) =>
            member.PropertyType.IsGenericType && member.PropertyType.GetGenericTypeDefinition() == typeof(EntitySet<>);

        /// <summary>
        /// True if loading an entity of type <paramref name="from"/> would,
        /// through the existing rules, load one of type <paramref name="to"/>.
        /// </summary>
        /// <param name="from">The starting type.</param>
        /// <param name="to">The type looked for.</param>
        private bool Reaches(Type from, Type to)
        {
            var visited = new HashSet<Type>();
            var pending = new Stack<Type>();
            pending.Push(from);

            while (pending.Count > 0)
            {
                var type = pending.Pop();
                if (Related(type, to))
                    return true;

                if (!visited.Add(type))
                    continue;

                foreach (var rule in _loadWith)
                {
                    if (Related(rule.EntityType, type))
                        pending.Push(rule.RelatedType);
                }
            }

            return false;
        }

        /// <summary>True if two types are the same or one derives from the other.</summary>
        /// <param name="a">One type.</param>
        /// <param name="b">The other type.</param>
        private static bool Related(Type a, Type b) => a.IsAssignableFrom(b) || b.IsAssignableFrom(a);

        /// <summary>True for the operators AssociateWith accepts.</summary>
        /// <param name="name">The operator's name.</param>
        private static bool IsAllowedOperator(string name) =>
            name == "Where" || name == "OrderBy" || name == "OrderByDescending" || name == "ThenBy" || name == "ThenByDescending";

        /// <summary>Removes conversions (such as the boxing to object) around an expression.</summary>
        /// <param name="e">The expression.</param>
        private static Expression StripConvert(Expression e)
        {
            while (e.NodeType == ExpressionType.Convert || e.NodeType == ExpressionType.ConvertChecked || e.NodeType == ExpressionType.TypeAs)
                e = ((UnaryExpression)e).Operand;
            return e;
        }

        /// <summary>Removes quoting around a lambda.</summary>
        /// <param name="e">The expression.</param>
        private static Expression StripQuote(Expression e)
        {
            while (e.NodeType == ExpressionType.Quote)
                e = ((UnaryExpression)e).Operand;
            return e;
        }

        /// <summary>The exception for a lambda that is not a plain member access.</summary>
        private static InvalidOperationException NotOfTheForm() =>
            new InvalidOperationException(
                "The expression must be of the form p => p.A, where p is the parameter and A is a navigation property.");
    }
}
