# Serios.Core

**A lightweight, attribute-driven object/relational mapper for SQL Server, modelled on LINQ to SQL's `DataContext` programming model.**

Serios.Core is the runtime half of **Serios**, a Visual Studio database designer. You design a `.dbmlx` model, Serios generates plain C# entity classes and a `DataContext` subclass, and this library does the rest: it loads rows into tracked objects, notices what you changed, and writes exactly those changes back in one transaction when you call `SubmitChanges()`.

```csharp
using var dc = new DataContext(connectionString);

var category = dc.GetTable<ProductCategory>().First(c => c.Name == "Bikes");
category.Name = "Bicycles";                    // just edit the object...

dc.SubmitChanges();                            // ...and only the changed column is UPDATEd
```

You can also use it without the designer. Entities are ordinary classes with a handful of attributes, so they are easy to write by hand.

---

## Table of contents

1. [Features](#features)
2. [Requirements](#requirements)
3. [Getting started](#getting-started)
4. [How-to guide](#how-to-guide)
   - [Define entities](#1-define-entities)
   - [Connect and manage lifetime](#2-connect-and-manage-lifetime)
   - [Read data](#3-read-data)
   - [Navigate relationships](#4-navigate-relationships)
   - [Insert](#5-insert-rows)
   - [Update](#6-update-rows)
   - [Delete](#7-delete-rows)
   - [Create a parent and its children together](#8-create-a-parent-and-its-children-together)
   - [Change or clear a relationship](#9-change-or-clear-a-relationship)
   - [Transactions and the Unit of Work](#10-transactions-and-the-unit-of-work)
   - [Optimistic concurrency](#11-optimistic-concurrency)
   - [Stored procedures, functions and raw SQL](#12-stored-procedures-functions-and-raw-sql)
   - [Override writes with stored procedures](#13-override-inserts-updates-and-deletes-with-stored-procedures)
   - [Composite and natural keys](#14-composite-and-natural-keys)
   - [Log the generated SQL](#15-log-the-generated-sql)
   - [Refresh, Detach and Attach](#16-refresh-detach-and-attach)
   - [Dependency injection](#17-dependency-injection)
   - [Single-table inheritance](#18-single-table-inheritance)
   - [Lifecycle hooks and custom writes](#19-lifecycle-hooks-and-custom-writes)
   - [Procedure and function methods](#20-procedure-and-function-methods)
   - [The mapping model and creating the database](#21-the-mapping-model-and-creating-the-database)
5. [How it works](#how-it-works)
6. [API reference](#api-reference)
7. [Mapping rules and conventions](#mapping-rules-and-conventions)
8. [Limitations](#limitations)
9. [Troubleshooting](#troubleshooting)
10. [Building from source](#building-from-source)
11. [Project layout](#project-layout)

---

## Features

**Programming model**
- **`DataContext`**: one object that owns the connection, tracks entities and flushes changes. Same load, mutate, `SubmitChanges()` workflow as LINQ to SQL.
- **Snapshot change tracking**: each entity is snapshotted when it is loaded. On `SubmitChanges()`, only entities that differ from their snapshot are updated, and only their changed columns appear in the `SET` clause.
- **LINQ queries translated to SQL**: `GetTable<T>()` returns an `EntityTable<T>` that is an `IQueryable<T>`, as LINQ to SQL's `Table<T>` is. `Where`, `OrderBy`, `Skip`/`Take`, `Select`, `Distinct`, joins, `Count`, `Any`, `Sum` and the rest run as one SELECT in the database, when the query is enumerated.
- **Deferred loading and load options**: navigation properties load on first use, or not at all with `DeferredLoadingEnabled = false`; `DataLoadOptions.LoadWith` loads related rows together with a query's results, one extra query per relationship.
- **`InsertOnSubmit` / `DeleteOnSubmit`**: register inserts and deletes, then flush them together.

**Relationships**
- **`EntityRef<T>`** (the "one" side, a struct as in LINQ to SQL) and **`EntitySet<T>`** (the "many" side) load related rows on first use. The context gives them their source when it loads an entity, as LINQ to SQL does, so entity code declares the fields and nothing more.
- **Every LINQ to SQL relationship shape**: a collection with or without a navigation property back, one-to-one relationships (`[InverseProperty]`), and foreign keys to a unique column other than the key (`[OtherKey]`).
- **Bidirectional fix-up**: `child.Parent = parent` and `parent.Children.Add(child)` are equivalent. Either direction updates the foreign key column and both sides of the relationship, with reentrancy protection.
- **Insert by reachability**: a new object linked to one the context already knows about (a new child added to a parent's collection, a new parent assigned to a child) is inserted without its own `InsertOnSubmit`, as in LINQ to SQL.
- **Dependency-ordered saves**: inserts, updates and deletes are sorted into one list, as in LINQ to SQL. A new parent is inserted before the children that reference it, and a row is deleted only after the rows that refer to it have been moved or deleted, whatever order you registered them in.
- **Generated-key propagation**: after a parent is inserted and receives its database-generated identity value, that value is copied into the foreign key columns of the children that point at it - pending ones, and already-loaded ones that were moved to it.

**Keys**
- **Identity keys**: excluded from the `INSERT`, and the generated value is read back with `SCOPE_IDENTITY()`.
- **Natural (manually assigned) keys**: `[Key]` with `[DatabaseGenerated(DatabaseGeneratedOption.None)]` includes the key in the `INSERT`.
- **Composite primary keys**: every key column is used in `UPDATE`, `DELETE` and `Refresh` `WHERE` clauses.
- **Composite foreign keys**: `[ForeignKey("A,B")]` names several FK columns, which take part in ordering and key propagation like a single one.
- **Single-table inheritance**: `[InheritanceMapping]` and `[Discriminator]` map a class hierarchy to one table, as in LINQ to SQL.
- **Schema-qualified tables**: `[Table("ProductCategory", Schema = "Production")]` is used in every statement. Entities without the attribute fall back to the bare class name.
- **Standard mapping attributes**: entities are mapped with `System.ComponentModel.DataAnnotations` (`[Key]`, `[DatabaseGenerated]`, `[Table]`, `[Column]`, `[ForeignKey]`, `[ConcurrencyCheck]`, `[Timestamp]`), so the same classes also work with validation and other tooling that reads them.

**Safety**
- **Transactional `SubmitChanges()`**: all inserts, deletes and updates run in one transaction: one you started (`BeginTransaction()`, `dc.Transaction` or a `TransactionScope`), or one the context creates and commits itself.
- **Connections on demand**: a context opens its connection when an operation needs it and closes it afterwards, as LINQ to SQL does, so an idle context holds nothing.
- **Rollback-safe in-memory state**: if anything fails partway through, generated keys and propagated foreign keys are restored to their pre-call values, so a retry starts from a clean state and cannot double-insert. This is complete for the automatic transaction; see the [caller-managed transaction note](#10-transactions-and-the-unit-of-work).
- **Optimistic concurrency, as in LINQ to SQL**: every column is checked against its loaded value by default (tune it per column with `[UpdateCheck]`, or add a `[Timestamp]` version column), so lost updates raise `ChangeConflictException` instead of silently overwriting. `ChangeConflicts`, `ConflictMode` and `RefreshMode` let you inspect and resolve the conflicts and retry.
- **Parameterised SQL**: all values are sent as `SqlParameter`s.

**Extensibility**
- **Stored-procedure write overrides**: `[InsertProcedure]`, `[UpdateProcedure]` and `[DeleteProcedure]` route a type's writes through your procedures.
- **Custom writes and lifecycle hooks, as in LINQ to SQL**: `InsertX` / `UpdateX` / `DeleteX` methods on your context with `ExecuteDynamicInsert` / `Update` / `Delete`, and `OnCreated`, `OnLoaded` and `OnValidate(ChangeAction)` on entities.
- **Data binding**: `EntitySet<T>` is an `IList<T>` that raises `CollectionChanged` (WPF) and `ListChanged`. Tables and queries are `IListSource`s, as in LINQ to SQL: bound to a grid they give a sortable list whose added and removed rows become inserts and deletes. `GetNewBindingList()` gives the same list directly.
- **Stored procedure, table-valued function, scalar function and raw SQL execution**: results map to tracked entities. Procedures support OUTPUT and INPUT/OUTPUT parameters, the RETURN value and several result sets.
- **`[Function]` methods, as in LINQ to SQL**: a context method marked `[Function]` calls a stored procedure through `ExecuteMethodCall`, or a function through `CreateMethodCallQuery`; scalar and table-valued functions can be used inside queries.
- **Mapping model and database creation**: `dc.Mapping` describes the tables, columns, keys and associations; `CreateDatabase`, `DeleteDatabase` and `DatabaseExists` work as in LINQ to SQL.
- **SQL logging**: assign any `TextWriter` to `DataContext.Log` to see every statement and its parameters.
- **`UnitOfWork` / `IUnitOfWork`**: a small wrapper for transaction and save orchestration, including `ExecuteInTransactionAsync`.

**Platform**
- Multi-targets **`net8.0`** and **`net472`**, so the same library works in modern .NET apps (.NET 8 and later) and in .NET Framework 4.7.2 hosts such as a Visual Studio extension.
- Uses **Microsoft.Data.SqlClient**, including `TrustServerCertificate` support, when you give it a connection string.
- **Bring your own connection**: `new DataContext(IDbConnection)` runs on any ADO.NET connection you supply (pooled, shared, instrumented or from another provider), with you or the context owning its lifetime.

---

## Requirements

| | |
|---|---|
| Database | SQL Server (including Express and LocalDB) |
| Runtime | .NET 8 or later (`net8.0`), or .NET Framework 4.7.2 (`net472`) |
| Language | The project builds with C# `LangVersion` 10 |
| Build OS | Windows with Visual Studio 2022 or the .NET SDK (the .NET Framework 4.7.2 targeting pack is needed for `net472`) |

---

## Getting started

### 1. Reference the library

Install from the GitHub Packages feed (`https://nuget.pkg.github.com/MaroisConsulting/index.json`, authenticate with a personal access token that has `read:packages`), or add the project to your solution / reference the built DLL.

```powershell
git clone https://github.com/MaroisConsulting/Serios.Core.git
```

Then, in your own `.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="..\Serios.Core\Serios.Core\Serios.Core.csproj" />
</ItemGroup>
```

### 2. Describe a table

```csharp
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Serios.Core;

[Table("ProductCategory", Schema = "Production")]
public class ProductCategory : BaseEntity
{
    [Key]                                      // IDENTITY column
    public int ProductCategoryID { get; set; }
    public string Name { get; set; }
}
```

### 3. Use it

```csharp
using Serios.Core;

const string cs =
    "Data Source=.\\SQLEXPRESS;Initial Catalog=AdventureWorks2017;" +
    "Integrated Security=True;TrustServerCertificate=True;";

using var dc = new DataContext(cs);

// CREATE
var bikes = new ProductCategory { Name = "Serios Demo" };
dc.InsertOnSubmit(bikes);
dc.SubmitChanges();
Console.WriteLine(bikes.ProductCategoryID);    // the real identity value, not 0

// READ
var found = dc.GetTable<ProductCategory>().FirstOrDefault(c => c.Name == "Serios Demo");

// UPDATE
found.Name = "Serios Demo (renamed)";
dc.SubmitChanges();

// DELETE
dc.DeleteOnSubmit(found);
dc.SubmitChanges();
```

> Queries on `GetTable<T>()` run in the database when enumerated: `First(c => c.Name == ...)` is a `SELECT TOP (1) ... WHERE`, not a scan of the table in memory (see [section 3](#3-read-data)).

---

## How-to guide

### 1. Define entities

You can write entities by hand, or let the Serios designer generate them from the tables you drop onto the `.dbmlx` surface. The generated code follows exactly the shape described here.

An entity must:

- derive from `BaseEntity`,
- have a public parameterless constructor (`GetTable<T>()` and `Query<T>()` require `new()`),
- expose one public property per column, named like the column (matching is case-insensitive) - with a setter, or with a field Serios can write (see [What counts as a column](#what-counts-as-a-column)),
- mark its key column(s) with `[Key]`.

#### Attributes

Mapping uses the standard `System.ComponentModel.DataAnnotations` attributes (add `using System.ComponentModel.DataAnnotations;` and `using System.ComponentModel.DataAnnotations.Schema;`). Only the stored-procedure overrides are Serios-specific, because DataAnnotations has no equivalent.

| Attribute | Applies to | Purpose |
|---|---|---|
| `[Table("name", Schema = "schema")]` | class | Table used in all SQL, rendered as `schema.name`. The schema is optional, and a dotted name such as `[Table("Production.ProductCategory")]` also works. Without the attribute, the class name is used as the table name. |
| `[Key]` | property | Marks a primary-key column. Put it on every key column for a composite key. |
| `[DatabaseGenerated(...)]` | key property | `Identity` (or `Computed`): the database generates the value, so it is left out of the `INSERT` and read back. `None`: you supply the value. If omitted, an integral key (`int`, `long`, `short`, `byte`, `decimal`) is assumed to be an identity, and any other type (`Guid`, `string`) is assumed to be supplied by you. A composite key is never generated. |
| `[ForeignKey("ScalarProp")]` | navigation property | Names the scalar FK property that this singular navigation keeps in sync. Drives insert ordering and generated-key propagation. Put it on the navigation property, not on the scalar. For a composite foreign key, name every FK property, comma-separated, in the order of the referenced entity's key properties: `[ForeignKey("OrderId,LineNo")]`. On an `EntitySet<T>` collection it names the **child's** FK properties instead, for a child with no navigation property back (see [Relationship shapes](#relationship-shapes)). |
| `[InverseProperty("Nav")]` | navigation property | On a reference without `[ForeignKey]`: the parent's side of a one-to-one relationship, `Nav` being the other entity's `[ForeignKey]` navigation back. On a collection: which of the child's `[ForeignKey]` navigations it is the other side of, when there is more than one. |
| `[OtherKey("Prop")]` | navigation property | Serios-specific (LINQ to SQL's `OtherKey`). The properties a foreign key refers to when they are not the referenced entity's key - a unique column such as a code. |
| `[Storage("_field")]` | property | Serios-specific (LINQ to SQL's `Storage`). The field the property stores its value in, which Serios writes instead of calling the setter. Only needed when the field is not found by convention (see [What counts as a column](#what-counts-as-a-column)). |
| `[Timestamp]` | property | Marks the version column, normally a `rowversion` (`timestamp`) column of type `byte[]`. The database generates it; Serios never writes it, reads it back after every save, and checks updates and deletes against it alone. |
| `[DatabaseGenerated(...)]` | non-key property | `Computed`: the database supplies the value on insert and update (a computed column, a default, a trigger-maintained column). `Identity`: on insert only. Either way the column is left out of `INSERT`/`UPDATE` and read back. |
| `[UpdateCheck(UpdateCheck.X)]` | property | Serios-specific (mirrors LINQ to SQL). When the column's loaded value is compared in the `WHERE` of an `UPDATE`/`DELETE`: `Always` (the default), `WhenChanged` or `Never`. See [section 11](#11-optimistic-concurrency). |
| `[ConcurrencyCheck]` | property | Same as `UpdateCheck.Always`, which is already the default. An ordinary writable column. |
| `[Column]` | property | States that the property is a column even though its type is not a scalar one (see [What counts as a column](#what-counts-as-a-column)). `[Column(TypeName = "...")]` also gives the SQL type to send the column's values as, which is only needed for a legacy `datetime` column or a non-Unicode string column. `[Column("name")]` maps the property to a column with a different name. |
| `[NotMapped]` | property | The property is not a column: never written, never tracked. It is still filled in when a query returns a column of that name, which is how to get an extra computed value back on an entity. |
| `[InsertProcedure("proc")]` | class | Serios-specific. Route INSERTs for this type through a stored procedure. |
| `[UpdateProcedure("proc")]` | class | Serios-specific. Route UPDATEs for this type through a stored procedure. |
| `[DeleteProcedure("proc")]` | class | Serios-specific. Route DELETEs for this type through a stored procedure. |
| `[InheritanceMapping(Code = ..., Type = typeof(...))]` | class | Serios-specific (mirrors LINQ to SQL). On the root class of a single-table hierarchy: maps a discriminator value to a class. Exactly one has `IsDefault = true`. See [section 18](#18-single-table-inheritance). |
| `[Discriminator]` | property | Serios-specific. The root-class column whose value says which class a row is (LINQ to SQL's `IsDiscriminator`). |
| `[DeleteOnNull]` | navigation property | Serios-specific (LINQ to SQL's `Association(DeleteOnNull = true)`). When the property is set to null - the entity was removed from its parent's `EntitySet` - `SubmitChanges` deletes the entity. See [section 9](#9-change-or-clear-a-relationship). |

> On **.NET Framework 4.7.2** the library references `System.ComponentModel.DataAnnotations` for you. Your own project needs the same assembly reference (add `<Reference Include="System.ComponentModel.DataAnnotations" />`, or *Add Reference* in Visual Studio) to use these attributes. On .NET 8 and later nothing extra is needed.

#### What counts as a column

Columns are found by convention, the way EF finds them. A public instance property with a getter and a setter is a column when its type is a **scalar** one:

- `bool`, the integer types, `float`, `double`, `decimal`, `char`, `string`,
- `DateTime`, `DateTimeOffset`, `TimeSpan` (and `DateOnly` / `TimeOnly` on .NET 8 and later),
- `Guid`, `byte[]`, any `enum`,
- and `Nullable<T>` of any of those.

A property of any other type is **not** a column: a `List<T>` or `ICollection<T>`, a dictionary, `object`, a class or struct of your own. It is left alone. It is not written, not tracked for changes and not concurrency-checked, so an entity can carry collections and helper objects freely.

Two attributes override the convention:

- `[Column]` makes a property a column whatever its type (for example a SQL Server spatial or `hierarchyid` type).
- `[NotMapped]` takes a scalar property out. Use it for a computed helper that has a setter.

Some column properties are handled specially rather than as ordinary columns:

- properties marked `[Key]` (the key),
- properties marked `[Timestamp]`, or `[DatabaseGenerated(Identity)]` / `[DatabaseGenerated(Computed)]` (the database generates them; they are read, never written),
- properties whose type derives from `BaseEntity` or is `EntitySet<T>` (navigations, never columns),
- `DataContext`.

A getter-only property is not a column, so a computed property without a setter needs no attribute. To map one that is - a read-only property backed by a field - mark it `[Column]` (or `[Storage("_field")]`) and Serios writes the field.

When a row is **loaded** (and when an entity is refreshed, or a generated key or foreign key is copied into it), Serios writes each column's value to the **field behind the property**, as LINQ to SQL writes a column's `Storage`, so setter logic - change notification, a foreign-key guard, `OnXChanging` methods - does not run. The field is the one `[Storage]` names, the compiler's field behind an auto-property, or a field of the property's type named like it with a leading underscore (`_name` or `_Name` for `Name`). A property with none of those is written through its setter.

When rows are **loaded**, each result column is written to the scalar (or `[Column]`) property of the same name, including a `[NotMapped]` one. That lets a query hand back an extra computed value:

```csharp
[NotMapped] public int OrderCount { get; set; }

var rows = dc.Query<Customer>("SELECT c.*, (SELECT COUNT(*) FROM Orders o WHERE o.CustomerID = c.CustomerID) AS OrderCount FROM Customer c");
```

#### A complete one-to-many pair

This is LINQ to SQL's shape, which the designer generates: `ProductCategory` (one) to `ProductSubcategory` (many). The entity declares the `EntitySet<T>` and `EntityRef<T>` fields; the context gives them their source when it loads the entity, so there is no loading code in the class.

```csharp
[Table("ProductCategory", Schema = "Production")]
public class ProductCategory : BaseEntity
{
    private readonly EntitySet<ProductSubcategory> _ProductSubcategories;

    public ProductCategory()
    {
        // "Many" side: the fix-up keeps both directions in sync.
        _ProductSubcategories = new EntitySet<ProductSubcategory>(
            onAdd:    x => x.ProductCategory = this,
            onRemove: x => x.ProductCategory = null);
    }

    [Key]
    public int ProductCategoryID { get; set; }
    public string Name { get; set; }

    public EntitySet<ProductSubcategory> ProductSubcategories
    {
        get => _ProductSubcategories;
        set => _ProductSubcategories.Assign(value);
    }
}

[Table("ProductSubcategory", Schema = "Production")]
public class ProductSubcategory : BaseEntity
{
    private int _ProductCategoryID;
    private EntityRef<ProductCategory> _ProductCategory;     // a struct: no initializer needed

    [Key]
    public int ProductSubcategoryID { get; set; }
    public string Name { get; set; }

    public int ProductCategoryID                            // the FK scalar
    {
        get => _ProductCategoryID;
        set
        {
            if (_ProductCategory.HasLoadedOrAssignedValue)
                throw new ForeignKeyReferenceAlreadyHasValueException();
            _ProductCategoryID = value;
        }
    }

    // "One" side: its setter does all the fix-up.
    [ForeignKey(nameof(ProductCategoryID))]
    public ProductCategory ProductCategory
    {
        get => _ProductCategory.Entity;
        set
        {
            var previous = _ProductCategory.Entity;
            if (previous == value && _ProductCategory.HasLoadedOrAssignedValue) return;

            if (previous != null)
            {
                _ProductCategory.Entity = null;
                previous.ProductSubcategories.Remove(this);
            }

            _ProductCategory.Entity = value;

            if (value != null)
            {
                value.ProductSubcategories.Add(this);
                _ProductCategoryID = value.ProductCategoryID;
            }
            else
            {
                _ProductCategoryID = default;      // for a nullable FK use `int?` and this becomes null
            }
        }
    }
}
```

Points worth knowing:

- The **singular** side carries `[ForeignKey]`, so `DataContext` can discover insert-order dependencies.
- The **collection** side wires `onAdd`/`onRemove` so `parent.Children.Add(child)` also sets `child.Parent`.
- Use the `EntityRef<T>` field itself (`_ProductCategory.Entity`), never a copy of it: it is a struct.
- The foreign key's setter may refuse a change while the reference holds a value, as LINQ to SQL's generated code does with `ForeignKeyReferenceAlreadyHasValueException`. Serios never calls it: it writes `_ProductCategoryID` directly when it loads the row or copies a new parent's key.
- On an entity no context tracks, a navigation property reads as `null`, or an empty collection.
- An `EntityRef<T>` or `EntitySet<T>` created with a loader of its own (`new EntityRef<T>(() => ...)`, `new EntitySet<T>(() => ..., onAdd, onRemove)`) keeps it; the context does not replace it.

### 2. Connect and manage lifetime

```csharp
using var dc = new DataContext(connectionString);
```

- Creating a context **does not connect**. The connection is opened when an operation needs it and closed again when the operation ends, as in LINQ to SQL. A server that cannot be reached is reported by the first query or save, not by the constructor.
- The connection stays open while a transaction is in progress: from `BeginTransaction()` to `Commit()`/`Rollback()`, while a transaction is assigned to `dc.Transaction`, or for the rest of a `TransactionScope` once the context has been used inside it.
- `DataContext` is `IDisposable`. Disposing releases the connection and any transaction the context began.
- A `DataContext` is a **unit of work**, not a long-lived singleton. Create one per operation, request or scope.
- A `DataContext` wraps a single connection and is **not thread-safe**.
- `dc.Connection` gives you the connection, for example to begin a transaction on it yourself.

#### Supplying your own `IDbConnection`

If you already have a connection (from a factory, a pool wrapper, a profiler, or another ADO.NET provider), pass it in:

```csharp
using var conn = new SqlConnection(connectionString);      // or any IDbConnection
using var dc   = new DataContext(conn);                    // you keep ownership of conn

// Or hand ownership over, so disposing the context disposes the connection too:
using var dc2 = new DataContext(new SqlConnection(connectionString), ownsConnection: true);
```

| Situation | Behaviour |
|---|---|
| Connection is **closed** when passed in | The context opens it for each operation and closes it again afterwards (it stays open for the length of a transaction). `Dispose` disposes it only if `ownsConnection: true`. |
| Connection is **already open** | The context uses it as is and never closes it (`Dispose` disposes it only if `ownsConnection: true`). |
| `ownsConnection` | Defaults to `false`: the caller owns the connection. |
| `null` connection | `ArgumentNullException`. |

A `DataContext` subclass (such as the one the Serios designer generates) must declare a matching constructor to pass the connection through to the base class:

```csharp
public class MyContext : DataContext
{
    public MyContext(string connectionString) : base(connectionString) { }
    public MyContext(IDbConnection connection, bool ownsConnection = false) : base(connection, ownsConnection) { }
}
```

Things to know:

- Several contexts can share one connection **sequentially**, but a connection must not be used by two threads or two active operations at once.
- The SQL Serios generates is **T-SQL**: `@parameters`, `SCOPE_IDENTITY()` and `SELECT * FROM function(...)`. A non-SQL-Server provider only works if it accepts that syntax. There is no dialect layer yet.
- To run inside a transaction you started yourself on the connection, assign it to `dc.Transaction` (see [section 10](#10-transactions-and-the-unit-of-work)).

### 3. Read data

#### LINQ queries: `GetTable<T>()`

`GetTable<T>()` returns the table as an `IQueryable<T>`. A query written on it is **deferred**: nothing runs until you enumerate it (`foreach`, `ToList()`) or call a terminal operator (`Count()`, `First()`, `Sum(...)`), and then the whole query runs as **one SELECT in the database**. Enumerating the same query again runs it again, as in LINQ to SQL. Add `using System.Linq;`.

```csharp
var page = dc.GetTable<Product>()
             .Where(p => p.ListPrice > 100m && p.Name.StartsWith("Road"))
             .OrderBy(p => p.Name)
             .Skip(20).Take(10)
             .ToList();                                    // SELECT ... WHERE ... ORDER BY ... OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY

int  count = dc.GetTable<Product>().Count(p => p.Discontinued);
bool any   = dc.GetTable<ProductCategory>().Any(c => c.Name == "Bikes");
var  bike  = dc.GetTable<ProductCategory>().FirstOrDefault(c => c.Name == "Bikes");
decimal? top = dc.GetTable<Product>().Max(p => (decimal?)p.ListPrice);

// Projections: only the columns used are read.
var names = dc.GetTable<Product>().Select(p => new { p.ProductID, p.Name }).ToList();

// Joins, in query syntax or method syntax.
var lines = from o in dc.GetTable<SalesOrderHeader>()
            join c in dc.GetTable<Customer>() on o.CustomerID equals c.CustomerID
            where c.TerritoryID == 4
            orderby o.OrderDate descending
            select new { o.SalesOrderID, c.AccountNumber, o.TotalDue };
```

What is translated:

| Operator | Notes |
|---|---|
| `Where` | Any condition built from what the next table lists. Captured variables become parameters. |
| `OrderBy`, `OrderByDescending`, `ThenBy`, `ThenByDescending` | On any value Serios can translate, not just columns. |
| `Skip`, `Take` | `TOP (n)` for `Take` alone; `OFFSET ... FETCH` (SQL Server 2012 or later) once `Skip` is used. |
| `Select` | Any projection. The columns it reads (also through navigation properties) are selected in SQL, and so are `Count()`, `Any()`, `Sum(...)` and the like over a collection navigation property, as subqueries - no query per row. The rest (constructors, other method calls) runs in memory on the results. A projection that includes a whole entity, or a reference navigation property, returns the tracked instance (or `null` when there is no related row). |
| `Distinct` | On the projected values, which must then all be translatable. As in LINQ to SQL, an `OrderBy` before `Distinct` is dropped; order after it. |
| `Join` | Inner join, also on a composite key written as anonymous objects (`new { a.X, a.Y } equals new { b.X, b.Y }`). |
| `join ... into g` (GroupJoin) | With `from x in g.DefaultIfEmpty()`, a `LEFT OUTER JOIN` (cast a column of `x` to a nullable type, `(decimal?)x.Total`, as the row may be missing). `g.Count()`, `g.Any(...)` and the like are subqueries; `g` itself in the result is the list of matching rows, read with one query per row, as in LINQ to SQL. |
| `GroupBy` | All four forms. `g.Key` and aggregates over the group (`g.Count()`, `g.Count(x => ...)`, `g.Sum(x => x.Qty)`, `g.Max(...)`, `g.Any(...)`, also after `g.Where(...)`/`g.Select(...)`) become `GROUP BY` and its aggregates; a `Where` after `GroupBy` is a `HAVING`. When the groups themselves are needed (the query returns them, or a projection uses `g` as a list), or the key is a whole entity (`GroupBy(o => o.Customer)`), the rows are read with one query and grouped in memory. |
| `Union`, `Concat`, `Intersect`, `Except` | `UNION`, `UNION ALL`, `INTERSECT`, `EXCEPT`, of values, objects with members, or entities. |
| `OfType<T>`, `Cast<T>` | On an inheritance hierarchy, `OfType` keeps the rows of that class (a discriminator test). |
| `SelectMany` | Over a collection navigation property, an inner join (`from c in Customers from o in c.Orders`). Over another table, a cross join, normally narrowed by a `where` - also written as `from o in Orders.Where(o => o.CustomerId == c.CustomerId)`. |
| `First`, `FirstOrDefault`, `Single`, `SingleOrDefault`, `Count`, `LongCount`, `Any`, `All`, `Contains`, `Sum`, `Min`, `Max`, `Average` | Run in the database. Paging, `Distinct` and grouping are honoured. As in LINQ to SQL, `Single(x => x.Key == value)` (or `First`, or a `Where` on the key followed by one of them) returns a row the context already tracks without a query. |

An operator SQL cannot apply directly to what comes before it - a `Where`, `OrderBy` or join after `Skip`/`Take`, a `Select` after `Distinct`, a join after `GroupBy` - runs over a derived table (`SELECT ... FROM (the query so far) AS t`), keeping the earlier ordering where it can.

Inside conditions, orderings, join keys and aggregates, Serios translates:

| Expression | SQL |
|---|---|
| Columns, captured variables, constants | Columns and parameters. `x == null` (also with a variable holding `null`) becomes `IS NULL`. |
| Reference navigation properties: `o.Customer.Region` | A `LEFT OUTER JOIN` to the related table, added once however often the property is used. |
| Entity comparisons: `o.Customer == customer`, `o.Customer == null` | A comparison of keys (single-column keys). |
| Collection navigation properties and other queries: `c.Orders.Any(...)`, `.All(...)`, `.Count()`, `.Count`, `.Sum(...)`, `.Min`, `.Max`, `.Average`, also after `.Where(...)` / `.Select(...)`; `dc.GetTable<T>().Any(t => t.Fk == c.Id)` | Correlated `EXISTS` / `NOT EXISTS` / `(SELECT COUNT(*) ...)` subqueries. |
| `+ - * / %`, `??`, `? :`, `!`, `&&`, `\|\|` | The SQL operators, `COALESCE` and `CASE`. Mixing integer and floating-point values casts as .NET does. |
| `string`: `+` / `Concat`, `Length`, `ToUpper`, `ToLower`, `Trim`, `TrimStart`, `TrimEnd`, `Substring`, `IndexOf` (also from a start position), `LastIndexOf`, `PadLeft`, `PadRight`, `Insert`, `Remove`, `Replace`, `Contains`, `StartsWith`, `EndsWith`, `IsNullOrEmpty`, `IsNullOrWhiteSpace`, `Equals`, `string.Compare(a, b) > 0`, `a.CompareTo(b) > 0` | The SQL string functions; `Contains` and the like become `LIKE` with wildcards escaped. |
| `x.ToString()`, `Convert.ToString`, `Convert.ToInt32` and the other `Convert.To...` methods | `CONVERT(NVARCHAR(MAX), ...)`, `CAST(... AS INT)` and the like. |
| `SqlMethods.Like(x.Code, "A_1%")` | `LIKE` with your own pattern. |
| `SqlMethods.DateDiffDay(start, end)` and the other units (`Year` ... `Nanosecond`) | `DATEDIFF(day, start, end)`. Called outside a query they count the same way. |
| `DateTime.Now`, `DateTime.UtcNow`, `DateTime.Today` | The database server's clock, as in LINQ to SQL: `GETDATE()`, `GETUTCDATE()`. |
| `DateTime`: `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Millisecond`, `DayOfYear`, `DayOfWeek`, `Date`, `TimeOfDay`, `AddYears` ... `AddMilliseconds` | `DATEPART`, `CONVERT(DATE, ...)`, `DATEADD`. |
| Date differences: `(a - b).Days`, `.Hours`, `.TotalDays`, `.TotalMinutes` and the rest, and comparisons of `a - b` with a `TimeSpan` | The exact difference, worked out from `DATEDIFF` in milliseconds. |
| `Math`: `Abs`, `Round`, `Floor`, `Ceiling`, `Truncate`, `Sqrt`, `Pow`, `Exp`, `Log`, `Log10`, `Sign`, `Sin`, `Cos`, `Tan`, `Asin`, `Acos`, `Atan`, `Atan2`, `Max`, `Min` | The SQL functions. |
| `Nullable`: `HasValue`, `Value`, `GetValueOrDefault()` | `IS NOT NULL`, the value, `COALESCE`. |
| `list.Contains(x.Col)` | `IN (...)`, up to 1000 values. |
| `query.Contains(x.Col)`, `x.Children.Select(c => c.Id).Contains(5)` | `IN (SELECT ...)`. |
| `x is Derived`, `(x as Derived) != null` | A test of the discriminator. |
| A cast to a derived class: `((Cat)a).Lives` | The derived class's column. |

Anything else - another method call in a condition, `Last`, `ElementAt`, `Aggregate`, an overload taking an `IEqualityComparer` - throws `NotSupportedException` when the query runs, rather than quietly loading the table. Call `AsEnumerable()` to continue in memory on purpose.

#### Compiled queries

`CompiledQuery.Compile` turns a query written as a function of a context and its arguments into a delegate to call many times, as in LINQ to SQL:

```csharp
static readonly Func<MyDataContext, string, IQueryable<Customer>> ByRegion =
    CompiledQuery.Compile((MyDataContext db, string region) => db.GetTable<Customer>().Where(c => c.Region == region));

var east = ByRegion(dc, "East").ToList();
```

Serios translates the query to SQL on each call (LINQ to SQL caches the translation); the call itself works the same way.

Things to know:

- As in LINQ to SQL, `Sum`, `Min`, `Max` and `Average` over no rows are `NULL`, which throws for a non-nullable result: cast the column to a nullable type (`Sum(x => (int?)x.Qty)`) to get `null` instead. `Average` of an integer column is computed as a floating-point average.
- Conditions follow SQL's `NULL` rules, as they do in LINQ to SQL: a comparison with a `NULL` column is neither true nor false, so `All(x => x.Qty > 0)` is not falsified by a row whose `Qty` is `NULL`.
- `query.ToString()` and `dc.GetCommand(query)` show the SQL a query will run, without running it.
- The functions follow SQL Server's rules, as they do in LINQ to SQL: `Length` (`LEN`) ignores trailing spaces, `Trim` removes spaces only, `Math.Round` rounds halves away from zero, string comparisons follow the column's collation, and `AddDays(1.5)` and the like add whole units.
- For another database, override `FormatSelect` (the statement layout, chiefly paging) and `FormatFunction` (the string, date and Math functions) - see the test project's SQLite context for an example.

#### A table whose type is known only at run time

`dc.GetTable(Type)` returns the same table as `GetTable<T>()`, seen through the non-generic `ITable`: it is an `IQueryable`, and it has `InsertOnSubmit(object)`, `DeleteOnSubmit(object)`, `Attach(object)` and the rest. `dc.ExecuteQuery(Type, sql, params object[])` is the matching form of `ExecuteQuery<T>`.

```csharp
ITable table = dc.GetTable(entityType);
table.InsertOnSubmit(newEntity);       // ArgumentException if it is not an entityType
var rows = ((IQueryable<Product>)table).Where(p => p.ListPrice > 100).ToList();
```

Every `EntityTable<T>` is also an `ITable<T>` (LINQ to SQL's interface with `InsertOnSubmit`, `Attach` and `DeleteOnSubmit`), so code can depend on that and be given a stand-in in tests.

#### Rows from a reader you executed: `Translate`

```csharp
using var cmd = new SqlCommand("SELECT * FROM Production.Product WHERE Color = @c", connection);
cmd.Parameters.AddWithValue("@c", "Red");
using var reader = cmd.ExecuteReader();

List<Product> red = dc.Translate<Product>(reader).ToList();   // tracked entities, as from ExecuteQuery
```

`Translate<T>(reader)` and `Translate(Type, reader)` turn the reader's current result set into entities (tracked, through the identity map), plain objects or a scalar column, exactly as `ExecuteQuery` would. `Translate(reader)` reads every result set and returns an `IMultipleResults`. The rows are read before `Translate` returns; the reader stays yours to dispose. `LoadOptions` are not applied, since the reader may still be holding the connection.

#### Data binding

As in LINQ to SQL, a table and a query are `IListSource`s: bind one to a grid (`grid.DataSource = dc.GetTable<Product>()`, or a query) and the grid gets a list of the rows that it can sort by any column. A row added to that list - through the grid's new row, once it is committed - is registered for insertion, and a row removed from it for deletion; nothing is sent until `SubmitChanges()`. `table.GetNewBindingList()` returns such a list directly.

#### By key: `Find`

```csharp
var c = dc.Find<ProductCategory>(5);   // composite key: pass values in [Key] declaration order
```

Returns the already-tracked instance without a database round trip if this context has it; otherwise runs `SELECT ... WHERE key = @key`. Returns `null` if the row does not exist.

#### Filtered in the database: `Where`

```csharp
var region = "East";
var rows = dc.Where<Customer>(c => c.Region == region && c.Active);
```

The condition is translated to SQL with parameters (values are never concatenated). Supported: `== != < <= > >=`, `&& || !`, null checks, bool columns, string `Contains/StartsWith/EndsWith/IsNullOrEmpty`, and `Contains` on a list or array (`IN`, max 1000 items). Anything else throws `NotSupportedException`; use `Query<T>` for those.

#### Async queries

Every way of reading has an async twin that waits for the database without holding a thread:

```csharp
var east    = await dc.GetTable<Customer>().Where(c => c.Region == "East").ToListAsync(ct);
var ann     = await dc.GetTable<Customer>().FirstOrDefaultAsync(c => c.Name == "Ann", ct);
var count   = await dc.GetTable<Customer>().CountAsync(c => c.Active, ct);
var total   = await dc.GetTable<OrderHeader>().SumAsync(o => o.Total, ct);
var byKey   = await dc.FindAsync<Customer>(5);
var rows    = await dc.ExecuteQueryAsync<Customer>("SELECT * FROM Customer WHERE Region = {0}", "East");
```

The operators are extension methods in `Serios.Core` (`QueryableAsyncExtensions`): `ToListAsync`, `ToArrayAsync`, `First`/`FirstOrDefault`/`Single`/`SingleOrDefaultAsync`, `CountAsync`, `LongCountAsync`, `AnyAsync`, `AllAsync`, `ContainsAsync`, `MinAsync`, `MaxAsync`, `SumAsync` and `AverageAsync`. They accept an optional `CancellationToken`, give the same results as the synchronous operators (the same SQL is built), and throw `InvalidOperationException` when called on an `IQueryable<T>` that did not come from a `DataContext`. On the context: `FindAsync`, `WhereAsync` and `ExecuteQueryAsync`.

Things to know:

- A context is not thread-safe. Await one operation before starting the next on the same context.
- Rows that **load options** (`LoadWith`, `AssociateWith`) fetch, and **navigation properties that load lazily**, are still read synchronously. For fully non-blocking reads, project what you need in the query itself.
- To run async queries inside a `TransactionScope`, create the scope with `TransactionScopeAsyncFlowOption.Enabled`, or the transaction does not follow the code past an `await`.
- Saving has an async twin too: `await dc.SubmitChangesAsync(ct)` (and `SubmitChangesAsync(ConflictMode, ct)`). It works out the changes and sends the statements exactly as `SubmitChanges` does, batched as `BatchSize` says, and commits or rolls back the transaction it starts without blocking. Overridden `InsertX`/`UpdateX`/`DeleteX` methods, stored-procedure mappings and your `OnValidate` hooks run synchronously, and a derived context that overrides `SubmitChanges(ConflictMode)` is not called by it. Cancelling rolls the save back.

#### Identity map

A context keeps one instance per row. Loading the same row again by any route returns the same object. The object you already have is **never** altered by a later query, whether or not it has unsaved changes, as in LINQ to SQL: everything read through one context stays consistent, and a save is checked against the values you actually saw. To pick up what the database holds now, call `dc.Refresh(entity)` (or `dc.Refresh(RefreshMode, entity)` to keep your changes), or use a new context.

`dc.ObjectTrackingEnabled = false` gives a read-only context that returns untracked entities (no identity map, nothing saved). Set it before the first query; it cannot be changed once a query has returned results. Registering or saving changes on a read-only context throws `InvalidOperationException`.

#### Filtered in SQL

```csharp
var expensive = dc.Query<Product>(
    "SELECT * FROM Production.Product WHERE ListPrice > @min ORDER BY Name",
    new { min = 1000m });
```

Parameters come from an anonymous object: each property becomes `@PropertyName`. Rows map to tracked entities, so you can edit and save them.

#### Column-to-property mapping

Result columns are matched to properties by name, case-insensitively. `.`, space and `-` in a column name become `_` before matching. Columns with no matching property are ignored. A `NULL` column sets the property to `null`, replacing any value the property is initialised with in code; a `NULL` in a column mapped to a non-nullable value type throws `InvalidOperationException`. See [Mapping rules](#mapping-rules-and-conventions) for the type rules.

### 4. Navigate relationships

Navigation properties load lazily on first access, using the entity's `DataContext`.

```csharp
var category = dc.GetTable<ProductCategory>().First();

foreach (var sub in category.ProductSubcategories)       // loads children now
    Console.WriteLine(sub.Name);

Console.WriteLine(category.ProductSubcategories.Count); // already loaded, no extra query

var parent = sub.ProductCategory;                        // loads the parent on first read
```

Each loads with one query of just the related rows. A reference whose row the context already tracks is found in the identity map without a query.

#### Turning deferred loading off

```csharp
dc.DeferredLoadingEnabled = false;      // before the first query
```

Navigation properties then hold only what was loaded with them (see load options, below) or assigned in code, and otherwise read as `null` or empty, as in LINQ to SQL. `entity.DataContext` also reads as `null` while it is off, so loaders of your own written as `DataContext?.Find<T>(...)` load nothing either. Turning `ObjectTrackingEnabled` off turns deferred loading off too, and it cannot be turned on again for that context.

#### Loading related rows with the query: `LoadOptions`

```csharp
var options = new DataLoadOptions();
options.LoadWith<ProductCategory>(c => c.ProductSubcategories);   // a collection
options.LoadWith<Product>(p => p.ProductSubcategory);              // a reference
options.AssociateWith<ProductCategory>(c => c.ProductSubcategories
                                              .Where(s => s.Active)
                                              .OrderBy(s => s.Name));
dc.LoadOptions = options;                                          // before the first query

var categories = dc.GetTable<ProductCategory>().ToList();          // 2 queries in all
```

- Every query that returns entities - `GetTable` queries, `Find`, `Where`, `Query`, stored procedures - loads the named relationships for all the entities it returned with **one extra query per relationship** (`WHERE fk IN (...)`), not one per entity. The related entities' own `LoadWith` rules then apply in turn.
- A reference or collection that is already loaded is left as it is. Loading never runs a property's setter, so no foreign key changes and nothing is marked as modified.
- `LoadWith` takes a `[ForeignKey]` navigation property, the parent's side of a one-to-one relationship, or an `EntitySet<T>` collection. For a collection, Serios finds the child's `[ForeignKey]` navigation that points back at the owner; if the child has more than one, mark the collection `[InverseProperty("NavigationName")]`.
- `AssociateWith` filters and orders a collection (`Where`, `OrderBy`, `ThenBy` and their descending forms), whether it is loaded by `LoadWith` or on first use - unless the collection has a loader of its own.
- Rules that would loop (`LoadWith` a parent's children and the children's parent, or a self-reference) are rejected, as in LINQ to SQL. The options are frozen once assigned, and `LoadOptions` cannot be set after a query has returned results.

### 5. Insert rows

```csharp
var category = new ProductCategory { Name = "Serios Demo" };

dc.InsertOnSubmit(category);          // or dc.GetTable<ProductCategory>().InsertOnSubmit(category)
dc.SubmitChanges();

Console.WriteLine(category.ProductCategoryID);   // generated identity, read back via SCOPE_IDENTITY()
```

What happens for each kind of key:

| Key | `INSERT` | After insert |
|---|---|---|
| Single integral `[Key]` (identity, the default), or `[DatabaseGenerated(Identity)]` | key column **excluded**; `SELECT CAST(SCOPE_IDENTITY() AS BIGINT)` appended | generated value is written to the key property |
| Single `[Key]` with `[DatabaseGenerated(None)]`, or a `Guid`/`string` key | key column **included** with your value | nothing to read back |
| Composite (two or more `[Key]`) | **all** key columns included | nothing to read back |
| No `[Key]` at all (legacy entity) | assumes a generated key named `{TypeName}_ID` | value read back into that property |

#### Saving in batches

`SubmitChanges` sends runs of inserts, updates or deletes that do not depend on each other as one command instead of one round trip per row. On SQL Server this is on by default, 100 statements to a command (and never more than 2,000 parameters, under SQL Server's limit of 2,100):

```csharp
dc.BatchSize = 250;   // the most statements in one command; 1 turns batching off
```

Generated keys, concurrency checks and conflicts work as they do row by row: each inserted entity gets its own key, and a conflict names the entity that caused it. Rows that cannot join a batch are saved one at a time: entities with an `InsertX`/`UpdateX`/`DeleteX` override or a stored-procedure mapping, entities with columns the database generates that are read back after the write (`[Timestamp]`, computed columns), and an insert whose key a later insert in the same run needs.

For another database, batching is off unless you turn it on: the provider must accept several statements in one command. Override `GetGeneratedKeySql()` and `GetRowCountSql()` (SQLite: `SELECT last_insert_rowid()` and `SELECT changes()`) and set `BatchSize`, or override `DefaultBatchSize`.

### 6. Update rows

Load, modify, save. There is no explicit "update" call.

```csharp
var category = dc.GetTable<ProductCategory>().First(c => c.Name == "Serios Demo");
category.Name = "Serios Demo (renamed)";
dc.SubmitChanges();
```

- Dirty detection compares current values with the snapshot taken at load (or after the last successful save).
- The `UPDATE` sets **only the changed columns** and matches on **all** key columns plus the loaded value of every concurrency-checked column (see [section 11](#11-optimistic-concurrency)).
- If nothing changed, no SQL is sent.
- After a successful `SubmitChanges()`, all tracked entities are re-snapshotted, so the next edit is detected correctly.
- **A key cannot be changed.** The key is the identity of the row. If a `[Key]` property of a tracked entity has been changed since it was loaded, `SubmitChanges()` throws `InvalidOperationException` before sending anything, and nothing is saved (the same rule as LINQ to SQL). To give a row a new key, delete the entity and insert a new one. Deleting or refreshing an entity whose key was changed in memory still addresses the row it was loaded from.

#### What has changed

As in LINQ to SQL, the table can tell you what an entity's next `UPDATE` would change, and what the row held when it was loaded:

```csharp
var products = dc.GetTable<Product>();

foreach (var m in products.GetModifiedMembers(product))
    Console.WriteLine($"{m.Member.Name}: {m.OriginalValue} -> {m.CurrentValue}");

Product asLoaded = products.GetOriginalEntityState(product);   // a new, untracked copy
```

- `GetModifiedMembers` lists the changed columns (a changed key column too), each with its current and original value. It is empty for an entity the context does not track, or one waiting to be inserted.
- `GetOriginalEntityState` returns a new instance holding the column values the entity had when it was loaded or last saved. Navigation properties are not copied. It returns the current values for an entity waiting to be inserted, and `null` for one the context does not track.

### 7. Delete rows

```csharp
dc.DeleteOnSubmit(category);
dc.SubmitChanges();
```

The entity must be one the context tracks (loaded, saved or attached); anything else throws `InvalidOperationException`, as in LINQ to SQL. To delete a row you have not loaded, attach an instance holding its values first (see [section 16](#16-refresh-detach-and-attach)), or simply run the `DELETE` with `dc.ExecuteCommand("DELETE FROM Category WHERE CategoryID = {0}", id)`.

Serios does not cascade deletes, but it does order them. When a parent and its children are deleted in the same `SubmitChanges()`, the children go first, whatever order you registered them in. A child that was moved to another parent is updated before its old parent is deleted, so this works in one call:

```csharp
foreach (var sub in oldCategory.ProductSubcategories.ToList())
    sub.ProductCategory = otherCategory;

dc.DeleteOnSubmit(oldCategory);
dc.SubmitChanges();                  // UPDATEs first, then the DELETE
```

The ordering reads `[ForeignKey]` navigation properties. Rows related only through a scalar FK column, with no navigation property, are deleted in the order you registered them, so register those children before their parents.

`InsertOnSubmit` on an entity that is registered for deletion cancels the delete.

### 8. Create a parent and its children together

Link the objects in memory, register **one** of them, and save once. Serios finds the rest, inserts the parent first and copies its generated key into the children.

```csharp
var category    = new ProductCategory    { Name = "Serios Test Category" };
var subcategory = new ProductSubcategory { Name = "Serios Test Subcategory" };

// Either direction works, and they are equivalent:
category.ProductSubcategories.Add(subcategory);
// subcategory.ProductCategory = category;

dc.InsertOnSubmit(category);      // the subcategory is found through category.ProductSubcategories
dc.SubmitChanges();

Console.WriteLine(subcategory.ProductCategoryID == category.ProductCategoryID);   // True
```

**Insert by reachability.** At `SubmitChanges()`, every *new* entity that can be reached through navigation properties from an entity the context tracks or has pending is inserted too, as in LINQ to SQL. So all of these save the new object without its own `InsertOnSubmit`:

```csharp
loadedCategory.ProductSubcategories.Add(new ProductSubcategory { Name = "New" });   // new child of a loaded parent
loadedSubcategory.ProductCategory = new ProductCategory { Name = "New" };           // new parent of a loaded child
dc.SubmitChanges();
```

In the second line the loaded subcategory receives the new category's generated key and is saved with an `UPDATE`. Registering more than one of the linked objects yourself, in any order, is still fine.

What reachability will and will not do:

- Only values already in memory are followed: a reference that was assigned or has been loaded, a collection that has been loaded. Saving never triggers a lazy load to look for new objects.
- An entity counts as new only if it has never belonged to a `DataContext`. One loaded by another context, loaded with `ObjectTrackingEnabled = false`, or already deleted is never inserted this way; pass it to `InsertOnSubmit` yourself if that is really what you want.
- `DeleteOnSubmit` on an entity that is only pending insert cancels the insert, and it stays cancelled even though the object is still linked to its parent.
- The context finds a navigation's value through the field behind the property: an `EntityRef<T>` / `EntitySet<T>` field named after the property (`_Customer`, `_CustomerRef`, `_Orders`), or an auto-property. Keep to that convention in hand-written entities.

If the parent was already saved, assigning the navigation property is enough. A setter written as in [section 1](#1-define-entities) copies the existing key into the child at assignment time; for a new child whose navigation is a plain auto-property, `SubmitChanges()` copies it from the assigned parent.

### 9. Change or clear a relationship

```csharp
sub.ProductCategory = otherCategory;   // moves it: removed from the old parent's collection, added to the new one
sub.ProductCategory = null;            // clears the FK scalar to default
dc.SubmitChanges();
```

Clearing saves `NULL` if the FK column is **nullable** (declare the scalar as `int?`).

When the FK cannot be null - a child that only exists as part of its parent - removing it from the parent means deleting it. Mark its navigation property `[DeleteOnNull]`, as LINQ to SQL's `DeleteOnNull` association does, and `SubmitChanges()` deletes the row:

```csharp
[ForeignKey(nameof(OrderID)), DeleteOnNull]
public SalesOrderHeader Order { get { ... } set { ... } }   // the setter clears OrderID when set to null

order.Lines.Remove(line);       // onRemove sets line.Order = null
dc.SubmitChanges();             // DELETE the line
```

Without `[DeleteOnNull]`, removing such a child throws `InvalidOperationException` at `SubmitChanges()`, naming the foreign key, before anything is sent - as LINQ to SQL does. Moving the child to another parent is not a removal. Serios sees the removal when the navigation property's field holds no entity and its foreign key went from a value to null (or 0), which is what a setter in the shape of [section 1](#1-define-entities) does. A key value of 0 counts as cleared, and a navigation property without a recognisable backing field is not checked. `GetChangeSet()` lists such a child under `Deletes`.

#### Relationship shapes

Besides the one-to-many pair of [section 1](#1-define-entities), Serios maps the other relationships LINQ to SQL can:

```csharp
// A collection with no navigation property back on the child: [ForeignKey] on the
// collection names the child's foreign key property.
[ForeignKey(nameof(OrderLine.OrderID))]
public EntitySet<OrderLine> Lines { get => _Lines; set => _Lines.Assign(value); }

// One-to-one: the side without the foreign key names the other side's navigation property.
[InverseProperty(nameof(EmployeeBadge.Employee))]
public EmployeeBadge Badge { get => _Badge.Entity; set => _Badge.Entity = value; }

// A foreign key to a unique column other than the key.
[ForeignKey(nameof(CountryCode)), OtherKey(nameof(Country.IsoCode))]
public Country Country { get => _Country.Entity; set { _Country.Entity = value; _CountryCode = value?.IsoCode; } }
```

- All three load on first use, with `LoadWith`, and in queries (`order.Lines.Any(...)`, `e.Badge.Number`, `c.Country.Name` become subqueries and joins).
- A child added to a collection with no navigation property back takes the owner's key when the changes are saved - after the owner is inserted, if it is new. Removing it from the collection does not clear its foreign key; set the key, or delete the child.
- A new entity reached through the parent's side of a one-to-one relationship is inserted, like any reachable entity.
- `CreateDatabase` creates a `UNIQUE` constraint for the columns an `[OtherKey]` foreign key refers to.

### 10. Transactions and the Unit of Work

#### Automatic (the default)

With no transaction started, `SubmitChanges()` creates one, runs everything, commits, and rolls back on failure.

```csharp
dc.InsertOnSubmit(a);
dc.DeleteOnSubmit(b);
dc.SubmitChanges();            // atomic
```

#### Explicit

```csharp
dc.BeginTransaction();
try
{
    dc.InsertOnSubmit(a);
    dc.SubmitChanges();
    // ... other work, including raw SQL calls, on the same transaction ...
    dc.Commit();
}
catch
{
    dc.Rollback();
    throw;
}
```

Every command the context runs while a transaction is open (reads, writes, procedure calls) enlists in it.

#### A transaction of your own

If you begin the transaction yourself, hand it to the context through `Transaction`, exactly as with LINQ to SQL. The context uses it for every command and leaves committing, rolling back and disposing to you:

```csharp
dc.Connection.Open();
using var tx = dc.Connection.BeginTransaction();
dc.Transaction = tx;

dc.InsertOnSubmit(a);
dc.SubmitChanges();            // inside tx, not committed

tx.Commit();
dc.Transaction = null;
```

The transaction must belong to `dc.Connection`; anything else throws `InvalidOperationException`.

#### `TransactionScope`

Inside a `System.Transactions.TransactionScope` the context joins the ambient transaction instead of starting its own. Queries and `SubmitChanges()` all take part in it, and it is the scope that commits or rolls back:

```csharp
using (var scope = new TransactionScope())
{
    dc.InsertOnSubmit(a);
    dc.SubmitChanges();

    other.InsertOnSubmit(b);   // another context: same ambient transaction
    other.SubmitChanges();

    scope.Complete();          // leave this out and everything is rolled back
}
```

The order of preference is LINQ to SQL's: an explicit local transaction (`BeginTransaction()` or `Transaction`) if there is one, otherwise the ambient transaction, otherwise one that `SubmitChanges()` creates and commits itself. Once a context has used its connection inside a scope it keeps it open until the scope is over, so that the work stays on one connection. Two contexts on two connections in one scope may be promoted to a distributed transaction, as with any ADO.NET code. The provider has to support `EnlistTransaction` (SQL Server does).

#### `UnitOfWork`

```csharp
var uow = new UnitOfWork(dc);

await uow.ExecuteInTransactionAsync(async () =>
{
    dc.InsertOnSubmit(a);
    dc.DeleteOnSubmit(b);
    await Task.CompletedTask;
});
// Begin -> your delegate -> SubmitChanges() -> Commit(). Any exception: Rollback() and rethrow.
```

`IUnitOfWork` exposes `DataContext`, `BeginTransaction()`, `Commit()`, `Rollback()`, `SaveChanges()` (a plain `SubmitChanges()`) and `ExecuteInTransactionAsync(Func<Task>)`. Database calls themselves are synchronous. The async wrapper is for composing your own awaited work inside the transaction.

#### What a failed `SubmitChanges()` leaves behind

If any insert, delete or update throws:

- the database transaction is rolled back (when the context owns it),
- generated keys written into earlier inserts, and foreign keys propagated from them, are **restored** to their original values,
- the pending insert and delete lists and the snapshots are left unchanged.

With the automatic transaction, you can fix the problem and call `SubmitChanges()` again without risking duplicate rows.

> **Known boundaries with a caller-managed transaction** (one you started with `BeginTransaction()`, assigned to `Transaction`, or a `TransactionScope`):
> - If `SubmitChanges()` **fails**, Serios restores the in-memory state but does not roll back your transaction, so inserts that already succeeded are still pending in it. Call `Rollback()` before retrying, or the retry will insert them again.
> - If `SubmitChanges()` **succeeds** and you then `Rollback()`, the in-memory tracking state has already advanced and is not rewound. Discard and recreate the `DataContext`.

### 11. Optimistic concurrency

Serios follows LINQ to SQL's model. Every `UPDATE` and `DELETE` only succeeds if the row still holds the values this context loaded. If someone else has changed the row in the meantime the statement matches nothing, and `SubmitChanges()` throws `ChangeConflictException` instead of overwriting their change.

#### Which columns are checked

**By default, every column.** An entity needs no attribute at all to be protected:

```csharp
customer.Name = "New name";
dc.SubmitChanges();
// UPDATE Customer SET Name = @Name
// WHERE CustomerID = @key_CustomerID AND Name = @concurrency_Name AND Region = @concurrency_Region AND ...
```

The values compared are the ones that were **loaded**, not the current ones. A column that was `NULL` is compared with `IS NULL`.

You can change that per column with `[UpdateCheck]`:

| Setting | Meaning |
|---|---|
| `UpdateCheck.Always` | Always compared. The default, and what `[ConcurrencyCheck]` means. |
| `UpdateCheck.WhenChanged` | Compared only if this entity changed the column. Two users editing different columns of the same row do not conflict. |
| `UpdateCheck.Never` | Never compared. |

```csharp
[UpdateCheck(UpdateCheck.Never)]
public string Notes { get; set; }
```

Use `Never` for columns SQL Server cannot compare with `=` (`xml`, `text`, `ntext`, `image`, `geography`, `geometry`), and consider it for very large columns, whose loaded value would otherwise be sent with every update.

**With a version column, only the version.** Mark a `rowversion` column `[Timestamp]` and the check is the key plus that one column; the other columns' settings are ignored. This is the cheapest and most reliable option when you control the schema:

```csharp
[Table("Customer", Schema = "dbo")]
public class Customer : BaseEntity
{
    [Key] public int CustomerID { get; set; }
    public string Name { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; }
}
```

The version is never written (SQL Server generates it) and is read back after every insert and update, so the same instance can be saved again and again.

#### Handling a conflict

When `SubmitChanges()` throws `ChangeConflictException`, nothing has been saved, and `dc.ChangeConflicts` lists the entities whose statement failed. Resolve them, then save again:

```csharp
try
{
    dc.SubmitChanges(ConflictMode.ContinueOnConflict);
}
catch (ChangeConflictException)
{
    dc.ChangeConflicts.ResolveAll(RefreshMode.KeepChanges);
    dc.SubmitChanges();
}
```

`RefreshMode` decides what happens to the entity's values. In every mode the entity's record of what the database holds is brought up to date, so the retry is checked against the current row.

| Mode | Result |
|---|---|
| `KeepChanges` | A merge: columns you changed keep your value, the rest take the database's. |
| `KeepCurrentValues` | You win: all your current values are kept and will overwrite the database's. |
| `OverwriteCurrentValues` | The database wins: your unsaved changes are discarded. |

`ConflictMode.FailOnFirstConflict` (the default, used by `SubmitChanges()`) stops at the first conflict; `ContinueOnConflict` attempts every change so that `ChangeConflicts` lists them all. Either way the call throws and the transaction is rolled back.

To look closer, each `ObjectChangeConflict` has the entity (`Object`), `IsDeleted` (the row no longer exists) and `MemberConflicts`: the columns someone else changed, each with its `OriginalValue`, `CurrentValue` and `DatabaseValue`. A member can be resolved on its own with `Resolve(RefreshMode)` or `Resolve(value)`; once all of an entity's members are resolved, so is the entity.

```csharp
foreach (var conflict in dc.ChangeConflicts)
    foreach (var member in conflict.MemberConflicts)
        Console.WriteLine($"{member.Member.Name}: loaded {member.OriginalValue}, now {member.DatabaseValue}, mine {member.CurrentValue}");
```

Deleted rows:

- **Deleting a row that is already gone is not a conflict.** There is nothing left to do, so it succeeds.
- **Updating a row that is gone is a conflict** with `IsDeleted` true. `ResolveAll(mode)` resolves it by no longer tracking the entity; `conflict.Resolve(mode)` and `ResolveAll(mode, false)` throw instead.

Outside a conflict, `dc.Refresh(RefreshMode, entity)` applies the same three modes to any entity.

#### Things to know

- **Dates.** A `DateTime` value is sent as `datetime2`, so a value read from a `datetime2` column compares equal when sent back. For a legacy `datetime` column add `[Column(TypeName = "datetime")]` to the property; otherwise SQL Server may compare the two types at different precision and report a conflict on a row nobody changed. `[Column(TypeName = ...)]` is honoured for the date/time types and for `varchar`/`char`/`nvarchar`/`nchar`.
- **Load whole rows.** The check compares every checked column with what was loaded. An entity loaded by `Query<T>` from a result set that leaves columns out holds defaults for them, and updating it will report a conflict.
- **Columns the database maintains.** A default, a computed column or a column a trigger changes must be marked `[DatabaseGenerated(DatabaseGeneratedOption.Computed)]` (or `Identity` if it is only set on insert). It is then left out of `INSERT`/`UPDATE` and read back after the save, so the next check uses the right value. `[ConcurrencyCheck]` does **not** mean "generated" any more; it is an ordinary writable column that is checked.
- **Stored-procedure writes** are not checked automatically. See the caveat in section 13.
- The Serios designer marks `timestamp`/`rowversion` columns `[Timestamp]` automatically.

### 12. Stored procedures, functions and raw SQL

All of these run on the context's connection and current transaction.

```csharp
// Stored procedure returning rows -> tracked entities (an ISingleResult<T>, which is also an IEnumerable<T>)
ISingleResult<Product> rows = dc.ExecuteSproc<Product>("dbo.GetProductsByCategory", new { categoryId = 3 });
object? status = rows.ReturnValue;     // the procedure's RETURN value

// Stored procedure, no result set  (always executed as a stored procedure). Returns the RETURN value, or 0.
int archived = dc.ExecuteNonQuery("dbo.ArchiveOldOrders", new { cutoff = DateTime.Today.AddYears(-1) });

// Table-valued function -> entities.  Executes: SELECT * FROM dbo.fn_TopProducts(@n)
IEnumerable<Product> top = dc.ExecuteFunction<Product>("dbo.fn_TopProducts", new { n = 10 });

// Scalar function.  Executes: SELECT dbo.fn_OrderTotal(@orderId)
decimal total = dc.ExecuteScalarFunction<decimal>("dbo.fn_OrderTotal", new { orderId = 43659 });

// Any scalar SQL
int count = dc.ExecuteScalar<int>("SELECT COUNT(*) FROM Production.Product WHERE ListPrice > @p", new { p = 100m });

// Raw SELECT -> entities
var items = dc.Query<Product>("SELECT TOP 5 * FROM Production.Product ORDER BY ListPrice DESC");

// Raw SQL command, LINQ to SQL style: {0}, {1}, ... become parameters. Returns the rows affected.
int moved = dc.ExecuteCommand("UPDATE Production.Product SET ProductSubcategoryID = {0} WHERE ProductSubcategoryID = {1}", 2, 1);

// Raw SELECT -> entities, LINQ to SQL style
var cheap = dc.ExecuteQuery<Product>("SELECT * FROM Production.Product WHERE ListPrice < {0}", 10m);

// ...or into any class (columns matched to properties by name, nothing tracked), or a scalar
var totals = dc.ExecuteQuery<CategoryTotal>("SELECT ProductSubcategoryID, COUNT(*) AS Products FROM Production.Product GROUP BY ProductSubcategoryID");
var names  = dc.ExecuteQuery<string>("SELECT Name FROM Production.Product WHERE ListPrice > {0}", 1000m);
```

#### OUTPUT parameters, RETURN values and several result sets

Pass an `OutputParameter<T>` for each `OUTPUT` parameter. Its `Value` is filled in once the call has run, the way LINQ to SQL fills a `ref` argument. `new OutputParameter<T>()` is a pure `OUTPUT` parameter; `new OutputParameter<T>(value)` sends `value` in as well (`INPUT/OUTPUT`).

```csharp
var total = new OutputParameter<int>();
var note  = new OutputParameter<string?>();             // strings are sent as nvarchar(max) unless you set Size
var rows  = dc.ExecuteSproc<Product>("dbo.SearchProducts", new { term = "bike", total, note });

int found = total.Value;
```

A procedure that returns more than one result set is called with `ExecuteSprocMultiple`, which returns an `IMultipleResults`. Read the result sets in the order the procedure returns them, giving each one's row type:

```csharp
using var results = dc.ExecuteSprocMultiple("dbo.GetOrderWithLines", new { orderId = 43659 });

var header = results.GetResult<SalesOrderHeader>().Single();     // tracked entities
var lines  = results.GetResult<SalesOrderDetail>().ToList();
var totals = results.GetResult<LineTotal>().ToList();            // any class or scalar, as for ExecuteQuery
object? rc = results.ReturnValue;
```

Every result set is read before `ExecuteSprocMultiple` returns, so the connection is released straight away. Asking for more result sets than the procedure returned throws `InvalidOperationException`.

`dc.CommandTimeout` sets how many seconds each command may run (the provider's default, normally 30, until you set it). `dc.GetChangeSet()` shows what the next `SubmitChanges()` would insert, update and delete without sending anything.

Notes:

- Parameter objects become `@PropertyName` parameters, and a C# `null` becomes `DBNull`.
- For `ExecuteFunction` and `ExecuteScalarFunction`, the argument list is built from the parameter object's properties **in declaration order**. Declare them in the order the function expects.
- `ExecuteScalar<T>` and `ExecuteScalarFunction<T>` return `default(T)` for `NULL`.
- `ExecuteNonQuery` always uses `CommandType.StoredProcedure`. For ad-hoc SQL use `ExecuteCommand`.
- `ExecuteSproc`, `ExecuteSprocMultiple` and `ExecuteNonQuery` add a `@RETURN_VALUE` parameter. A procedure that returns nothing gives a `ReturnValue` of `null` (`0` from `ExecuteNonQuery`).
- `OutputParameter<T>` also works with `Query` and `ExecuteScalar` (for example `SET @n = @@ROWCOUNT` in your SQL).
- `ExecuteCommand` and `ExecuteQuery` take LINQ to SQL's positional placeholders: each value is sent as a parameter named `@p0`, `@p1`, ..., and a `null` value is written as `NULL` (so compare with `IS NULL` yourself). Use `{{` and `}}` for literal braces.
- `ExecuteCommand` changes rows behind the context's back: entities it has already loaded keep their old values until you `Refresh` them.

### 13. Override inserts, updates and deletes with stored procedures

If your database only allows writes through procedures, decorate the entity:

```csharp
[Table("Customer", Schema = "dbo")]
[InsertProcedure("dbo.usp_Customer_Insert")]
[UpdateProcedure("dbo.usp_Customer_Update")]
[DeleteProcedure("dbo.usp_Customer_Delete")]
public class Customer : BaseEntity
{
    [Key] public int CustomerID { get; set; }
    public string Name  { get; set; }
    public string Email { get; set; }
}
```

Your usual code is unchanged: `InsertOnSubmit` / edit / `DeleteOnSubmit` followed by `SubmitChanges()`. Serios simply calls the procedure instead of generating SQL. You can override any one, two or all three operations.

**Parameter contract.** Procedure parameter names must match property names (`@PropertyName`):

| Operation | Parameters passed |
|---|---|
| Insert | every column property, plus the key columns when they are not database-generated. For a single generated key, an extra **`OUTPUT`** parameter named after the key property (`@CustomerID`), which Serios reads back into the entity. |
| Update | every **changed** property, plus **all** key columns |
| Delete | **all** key columns |

```sql
CREATE PROCEDURE dbo.usp_Customer_Insert
    @Name  nvarchar(100),
    @Email nvarchar(200),
    @CustomerID int OUTPUT
AS
BEGIN
    INSERT dbo.Customer (Name, Email) VALUES (@Name, @Email);
    SET @CustomerID = SCOPE_IDENTITY();
END
GO

CREATE PROCEDURE dbo.usp_Customer_Update
    @CustomerID int,
    @Name  nvarchar(100) = NULL,   -- only changed columns are passed, so make the rest optional
    @Email nvarchar(200) = NULL
AS
    UPDATE dbo.Customer
       SET Name  = COALESCE(@Name,  Name),
           Email = COALESCE(@Email, Email)
     WHERE CustomerID = @CustomerID;
GO

CREATE PROCEDURE dbo.usp_Customer_Delete @CustomerID int AS
    DELETE dbo.Customer WHERE CustomerID = @CustomerID;
GO
```

Because the update procedure receives only the changed columns, give the others default values. The `COALESCE` pattern above cannot set a column to `NULL`. If you need that, write the procedure differently (for example with one flag parameter per nullable column).

> **Concurrency caveat:** concurrency checking is **not** enforced automatically for procedure-backed updates and deletes, because the procedure owns the `WHERE` clause. Serios does throw `ChangeConflictException` if the procedure reports **zero rows affected**, so keep `SET NOCOUNT OFF` (the default) and check your own rowversion inside the procedure.

### 14. Composite and natural keys

#### Composite primary key (for example a junction table)

```csharp
[Table("ProductProductPhoto", Schema = "Production")]
public class ProductProductPhoto : BaseEntity
{
    // DataContext identifies the row by *all* [Key] properties. A composite key is never
    // database-generated, so [DatabaseGenerated(None)] is optional here but makes it explicit.
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public int ProductID      { get; set; }
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public int ProductPhotoID { get; set; }
    public bool Primary { get; set; }
}
```

- All key columns are supplied by you on insert and matched together in `UPDATE`, `DELETE` and `Refresh`.
- Key columns are never part of an `UPDATE`'s `SET` clause. To "change" a key, delete the row and insert a new one.

#### Natural single-column key

```csharp
[Table("Country", Schema = "dbo")]
public class Country : BaseEntity
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int CountryID { get; set; }                                       // you assign it
    public string Name { get; set; }
}
```

Use `[DatabaseGenerated(DatabaseGeneratedOption.None)]` whenever an integral key column is **not** an `IDENTITY` column. Without it, an `int`/`long` key is assumed to be an identity and is omitted from the `INSERT`, so SQL Server either rejects the row (`NULL` into a `NOT NULL` key) or applies a column default, and nothing is read back. If you set `None` on a real identity column, SQL Server rejects the explicit value. `Guid` and `string` keys are assumed to be supplied by you, so they need no attribute.

#### Composite foreign key

A child that refers to a composite-key parent names all its FK properties in one `[ForeignKey]`, in the order of the parent's `[Key]` properties:

```csharp
[Table("OrderLineNote")]
public class OrderLineNote : BaseEntity
{
    [Key] public int NoteId { get; set; }
    public int OrderId { get; set; }
    public int LineNo  { get; set; }
    public string Text { get; set; }

    [ForeignKey("OrderId,LineNo")]          // -> OrderLine's [Key] OrderId, then [Key] LineNo
    public OrderLine Line { get; set; }
}
```

Everything a single-column foreign key does works the same way: a new parent is inserted before the children that point at it, a deleted parent goes after its children, and when a child is pointed at a parent (new or already saved) every key value is copied into the matching FK property.

### 15. Log the generated SQL

```csharp
dc.Log = Console.Out;          // or any TextWriter: a StringWriter, a file, ILogger bridge...
```

Before every database round trip, the statement text and each parameter are written, in LINQ to SQL's format:

```
UPDATE Production.ProductCategory SET Name = @Name WHERE ProductCategoryID = @key_ProductCategoryID
-- @Name: Input NVarChar (Size = 0; Prec = 0; Scale = 0) [Serios Demo (renamed)]
-- @key_ProductCategoryID: Input Int (Size = 0; Prec = 0; Scale = 0) [5]
-- Context: Serios.Core Model: AttributedMetaModel Build: 3.0.0.0
```

The parameters of a translated query are named `@p0`, `@p1`, ..., as in LINQ to SQL.

Leave `Log` as `null` (the default) to disable it. It costs only a null check.

### 16. Refresh, Detach and Attach

```csharp
dc.Refresh(entity);              // reload this row from the database, discard in-memory edits, re-snapshot
dc.Detach(entity);               // stop tracking: later edits are ignored by SubmitChanges
dc.Attach(entity);               // start tracking an existing row as unmodified
dc.Attach(entity, true);         // ...as modified: every column is written by the next SubmitChanges
dc.Attach(entity, original);     // ...with its original values: the difference is written
dc.AttachAll(entities);          // and AttachAll(entities, true)
dc.Track(entity);                // low-level: snapshot and add to the tracked list
```

`Refresh(entity)` matches on all key columns and does nothing if the row no longer exists. `Refresh(RefreshMode, entity)` lets you keep your changes instead of discarding them (see [section 11](#11-optimistic-concurrency)) and throws if the row is gone.

`Attach` is for an entity that already exists in the database but was not loaded by this context: built from a DTO, deserialized, or loaded by another context. The three forms are LINQ to SQL's:

| Call | The entity is treated as | Next `SubmitChanges()` |
|---|---|---|
| `Attach(entity)` | unmodified: its current values are what the row holds | saves only what you change after attaching, checked against the attached values |
| `Attach(entity, true)` | modified, original values unknown | writes every column. Allowed only for a type with a `[Timestamp]` version (checked against the version the entity carries) or with every column `[UpdateCheck(UpdateCheck.Never)]` |
| `Attach(entity, original)` | changed wherever it differs from `original` | writes the differences, checked against `original`'s values |

A typical web-API update, where the client sends back the version it read:

```csharp
dc.Attach(customerFromRequest, asModified: true);   // Customer has [Timestamp] RowVersion
dc.SubmitChanges();                                 // UPDATE ... WHERE CustomerID = @id AND RowVersion = @version
```

Attaching an entity the context already tracks (or has pending insert) throws `InvalidOperationException`; attaching one whose key belongs to a different tracked object throws `DuplicateKeyException`. A context keeps exactly one object per row.

### 17. Dependency injection

A `DataContext` tracks the entities it loads and is not thread-safe, so register it with a **scoped** lifetime. Creating one is cheap: it does not connect until it is first used.

```csharp
services.AddScoped(_ => new DataContext(configuration.GetConnectionString("Default")));
services.AddScoped<IUnitOfWork, UnitOfWork>();
```

To control how the connection is created, register an `IDbConnection` and let the context use it:

```csharp
services.AddScoped<IDbConnection>(_ => new SqlConnection(configuration.GetConnectionString("Default")));
services.AddScoped(sp => new DataContext(sp.GetRequiredService<IDbConnection>()));   // the container disposes the connection
services.AddScoped<IUnitOfWork, UnitOfWork>();
```

### 18. Single-table inheritance

Several classes can share one table, told apart by a discriminator column, as with LINQ to SQL's inheritance mapping. Put the mappings on the root class, mark the discriminator property, and derive the other classes from the root:

```csharp
[Table("Contact")]
[InheritanceMapping(Code = "C", Type = typeof(Contact), IsDefault = true)]
[InheritanceMapping(Code = "E", Type = typeof(EmployeeContact))]
[InheritanceMapping(Code = "V", Type = typeof(VendorContact))]
public class Contact : BaseEntity
{
    [Key] public int ContactId { get; set; }
    [Discriminator] public string ContactType { get; set; }
    public string Name { get; set; }
}

public class EmployeeContact : Contact
{
    public string? Department { get; set; }      // a nullable column, NULL for the other classes
}

public class VendorContact : Contact
{
    public string? AccountNo { get; set; }
}
```

- **Loading.** Each row becomes an instance of the class its discriminator value maps to. `GetTable<Contact>()` returns all three classes; a value with no mapping (or `NULL`) gives the default class.
- **Querying a derived class.** `GetTable<VendorContact>()`, `Where<VendorContact>(...)` and `Find<VendorContact>(id)` only return rows mapped to that class or a class derived from it (Serios adds `[ContactType] IN (...)` to the SQL).
- **One object per row.** Identity is shared across the hierarchy: `Find<Contact>(5)` and `Find<VendorContact>(5)` return the same instance if row 5 is a vendor, and `Find<EmployeeContact>(5)` returns `null`.
- **Inserting.** The discriminator is set from the new object's class, whatever the property held.
- **Updating and deleting** work as for any entity, against the root's table.
- Columns that only a derived class has must be nullable in the table, since the other classes never write them.
- The root class must not be abstract, and every mapped class needs a public parameterless constructor.

### 19. Lifecycle hooks and custom writes

#### Entity hooks

`BaseEntity` has the hooks LINQ to SQL generates as partial methods. Override them in an entity:

```csharp
public class Customer : BaseEntity
{
    protected override void OnCreated() { /* the object was created, by you or by a query */ }
    protected override void OnLoaded()  { /* the object was just loaded from a row */ }

    protected override void OnValidate(ChangeAction action)
    {
        if (action != ChangeAction.Delete && string.IsNullOrWhiteSpace(Name))
            throw new ValidationException("A customer needs a name.");
    }
}
```

- `OnCreated` runs from `BaseEntity`'s constructor: after the derived class's field and property initializers, before the body of its own constructor.
- `OnLoaded` runs after a row is loaded into a new object (and tracked). It does not run when a query returns an object the context already tracks, nor on `Refresh`.
- `OnValidate` runs during `SubmitChanges()` for every entity about to be inserted, updated or deleted, before any statement is sent. Throwing stops the save with nothing written; changes made to the entity here are saved.

#### Custom insert, update and delete

As with LINQ to SQL's `InsertX` / `UpdateX` / `DeleteX` partial methods, a method on your context named `Insert`, `Update` or `Delete` followed by the entity's class name, taking the entity, replaces what `SubmitChanges()` does for that type. It can be private. `ExecuteDynamicInsert`, `ExecuteDynamicUpdate` and `ExecuteDynamicDelete` do the default - including generated keys, concurrency checks and `[InsertProcedure]`-style procedures - so an override can add to it rather than replace it:

```csharp
public class SalesContext : DataContext
{
    public SalesContext(string connectionString) : base(connectionString) { }

    private void InsertCustomer(Customer customer)
    {
        customer.CreatedOn = DateTime.UtcNow;
        ExecuteDynamicInsert(customer);
    }

    // A soft delete: the row is kept, marked inactive.
    private void DeleteCustomer(Customer customer) =>
        ExecuteCommand("UPDATE Sales.Customer SET Active = 0 WHERE CustomerID = {0}", customer.CustomerID);
}
```

- The methods run inside `SubmitChanges()`'s transaction, and so does any command they run on the context.
- An override for a base class applies to its derived classes, unless they have their own.
- An insert override that does not call `ExecuteDynamicInsert` must set a database-generated key itself; Serios reads back generated columns by key afterwards.
- `OnValidate` runs before the override.
- `ExecuteDynamic*` can only be called during `SubmitChanges()`.

#### Overriding `SubmitChanges` and `Dispose`

As in LINQ to SQL, `SubmitChanges(ConflictMode)` is virtual, so a context can add to every save - `SubmitChanges()` calls it too - and `Dispose(bool)` is the protected virtual method to release a derived context's own resources:

```csharp
public override void SubmitChanges(ConflictMode failureMode)
{
    var changes = GetChangeSet();
    foreach (var entity in changes.Inserts.Concat(changes.Updates).OfType<IAudited>())
        entity.ModifiedOn = DateTime.UtcNow;

    base.SubmitChanges(failureMode);
}
```

### 20. Procedure and function methods

LINQ to SQL's designer gives a context one method per stored procedure or function, marked `[Function]`. Serios supports the same methods, written the same way:

```csharp
public class SalesContext : DataContext
{
    public SalesContext(string connectionString) : base(connectionString) { }

    // A stored procedure that returns rows, with an INPUT/OUTPUT parameter.
    [Function(Name = "dbo.SearchProducts")]
    public ISingleResult<Product> SearchProducts([Parameter(DbType = "NVarChar(50)")] string term, ref int? total)
    {
        var result = ExecuteMethodCall(this, (MethodInfo)MethodBase.GetCurrentMethod()!, term, total);
        total = (int?)result.GetParameterValue(1);
        return (ISingleResult<Product>)result.ReturnValue!;
    }

    // A stored procedure with no rows: ReturnValue is its RETURN value.
    [Function(Name = "dbo.ArchiveOldOrders")]
    public int ArchiveOldOrders(DateTime cutoff) =>
        (int)ExecuteMethodCall(this, (MethodInfo)MethodBase.GetCurrentMethod()!, cutoff).ReturnValue!;

    // A procedure with several result sets.
    [Function(Name = "dbo.GetOrderWithLines")]
    [ResultType(typeof(SalesOrderHeader))]
    [ResultType(typeof(SalesOrderDetail))]
    public IMultipleResults GetOrderWithLines(int orderId) =>
        (IMultipleResults)ExecuteMethodCall(this, (MethodInfo)MethodBase.GetCurrentMethod()!, orderId).ReturnValue!;

    // A scalar function: called on its own, or inside a query.
    [Function(Name = "dbo.ufnGetStock", IsComposable = true)]
    public int? GetStock(int? productId) =>
        (int?)ExecuteMethodCall(this, (MethodInfo)MethodBase.GetCurrentMethod()!, productId).ReturnValue;

    // A table-valued function: a query to compose with.
    [Function(Name = "dbo.ufnTopProducts", IsComposable = true)]
    public IQueryable<Product> TopProducts(int count) =>
        CreateMethodCallQuery<Product>(this, (MethodInfo)MethodBase.GetCurrentMethod()!, count);
}
```

```csharp
int? total = null;
var found = dc.SearchProducts("bike", ref total);

var lowStock = dc.GetTable<Product>().Where(p => dc.GetStock(p.ProductID) < 10).ToList();   // dbo.ufnGetStock([t0].[ProductID]) in the SQL
var redTop = dc.TopProducts(20).Where(p => p.Color == "Red").OrderBy(p => p.Name).ToList(); // FROM dbo.ufnTopProducts(@p1) AS [t0] WHERE ...
```

- `[Function(Name = "...")]` is written into the SQL as given, so include the schema (`dbo.`). Without a name, the method's name is used.
- A procedure (no `IsComposable`) runs as a stored procedure. `ReturnValue` is an `ISingleResult<T>` (tracked entities, or plain objects or a scalar column for other types) or an `IMultipleResults` when the method returns one, and the RETURN value otherwise.
- A `ref` parameter is sent as `INPUT/OUTPUT`, an `out` parameter as `OUTPUT`; read what came back with `GetParameterValue(index)`. A string or binary output is declared at its largest size unless `[Parameter(DbType = "NVarChar(50)")]` says otherwise.
- `[Parameter(Name = "...")]` renames the database parameter; `[Parameter(DbType = "...")]` sets its type and size.
- A scalar function (`IsComposable = true`) runs as `SELECT name(@a, ...)` when called directly. Inside a query, it is called in the query's SQL.
- A table-valued function returning entities composes like a table: `Where`, `OrderBy`, joins and the rest become one `SELECT ... FROM name(@a, ...)`. For a non-entity row type, `SELECT * FROM name(...)` runs when the query is enumerated, and further operators run in memory.
- `ExecuteSproc`, `ExecuteFunction` and the other calls in [section 12](#12-stored-procedures-functions-and-raw-sql) still work and need no method.

### 21. The mapping model and creating the database

`dc.Mapping` returns a `MetaModel` (in `Serios.Core.Mapping`) describing the context the way LINQ to SQL's does:

```csharp
MetaModel model = dc.Mapping;

foreach (MetaTable table in model.GetTables())
{
    Console.WriteLine(table.TableName);
    foreach (MetaDataMember column in table.RowType.DataMembers.Where(m => !m.IsAssociation))
        Console.WriteLine($"  {column.MappedName} {column.DbType}{(column.IsPrimaryKey ? " (key)" : "")}");
}

MetaType type = model.GetMetaType(typeof(Product))!;
MetaAssociation category = type.Associations.Single(a => a.ThisMember.Name == "Category");
```

- The tables are those the context declares as `EntityTable<T>` or `ITable<T>` fields or properties (for example `public EntityTable<Product> Products => GetTable<Product>();`), plus every table their associations lead to. `GetTable(Type)` and `GetMetaType(Type)` answer for any entity type.
- `MetaType` gives the columns (`DataMembers`), key (`IdentityMembers`, `DBGeneratedIdentityMember`), `VersionMember`, `Associations` and the inheritance hierarchy (`InheritanceRoot`, `InheritanceBase`, `DerivedTypes`, `InheritanceCode`, `Discriminator`).
- `MetaAssociation` gives both sides of a relationship: `ThisMember`, `OtherType`, `OtherMember`, `ThisKey`, `OtherKey`, `IsForeignKey`, `IsMany`, `IsNullable` and `DeleteOnNull`.
- `GetFunctions()` and `GetFunction(MethodInfo)` describe the `[Function]` methods.

Creating, checking and deleting the database the connection string names:

```csharp
using var dc = new SalesContext("Data Source=.;Initial Catalog=SalesTest;Integrated Security=True;TrustServerCertificate=True");

if (dc.DatabaseExists())
    dc.DeleteDatabase();

dc.CreateDatabase();
```

- `CreateDatabase` runs `CREATE DATABASE` on a separate connection to `master`, then creates a table for each table of `Mapping`: its columns, primary key and foreign keys. `dc.GetCreateDatabaseScript()` returns those statements without running them, to review or run yourself.
- Column types come from `[Column(TypeName = "...")]` when given, otherwise from the property type: `NVARCHAR(MAX)` (or `NVARCHAR(n)` with `[MaxLength(n)]` or `[StringLength(n)]`), `INT`, `BIT`, `DECIMAL(29, 4)`, `DATETIME`, `UNIQUEIDENTIFIER`, `ROWVERSION` for a `byte[]` `[Timestamp]`, and so on. A generated integer key is `IDENTITY(1,1)`. A column allows `NULL` if its type does (a reference type without `[Required]`, or a `Nullable<T>`).
- A hierarchy gets one table with every class's columns; those only a derived class has allow `NULL`.
- A computed column (`[DatabaseGenerated(Computed)]`) is created as an ordinary column, since its expression is not part of the mapping. Indexes, defaults and check constraints are not created.
- With `AttachDbFilename`, the data file is created at that path.
- `DeleteDatabase` closes the context's connection, clears its connection pool and runs `DROP DATABASE`. Another open connection to the database still prevents the drop.
- These three methods need a SQL Server connection (override `CreateServerConnection` for anything else). An opened `SqlConnection` forgets its password unless `Persist Security Info=True`, so with SQL Server authentication call them before the context first uses its connection.

---

## How it works

### Change tracking

```
GetTable / Query / ExecuteSproc ...  ->  rows mapped to entities  ->  Track(): snapshot property values
                                                                            |
      you edit properties  ----------------------------------------------->|
                                                                            v
SubmitChanges(): entity is "dirty" if any tracked property != its snapshot
```

The snapshot covers each entity's column properties, including database-generated ones, and its key. It is what the entity believes the database row holds, so it is also what an `UPDATE` or `DELETE` is checked against.

### `SubmitChanges()` step by step

1. Use the active transaction, or start one that this call owns.
2. **Find new entities by reachability**: every new entity linked, through navigation values already in memory, to one the context tracks or has pending is added to the pending inserts.
3. **Order every change in one list**: inserts (in registration order), then updates, then deletes, adjusted wherever a `[ForeignKey]` navigation requires it. A new parent goes before whatever refers to it, and a row is deleted only after the changed or deleted rows that refer to it. Changes that depend on each other in a cycle throw `InvalidOperationException` here, before anything is sent.
4. **Capture** each insert candidate's key and column values so they can be restored on failure.
5. **Run the list in order.** After each `INSERT` (or insert procedure) the generated key is read back and copied into the entities that point at it - other pending inserts, and tracked entities that were re-pointed at it, which are updated later in the list. Each `UPDATE` sets only the changed columns.
6. If this call owns the transaction, **commit**.
7. Only now update in-memory state: start tracking the new entities, re-snapshot everything, clear the pending lists.
8. On any exception: **restore** the captured values, roll back (if owned) and rethrow.

### Relationship fix-up

`EntityRef<T>` is a lazy single reference (`HasLoadedValue` tells you whether it has been loaded or assigned without triggering a load). `EntitySet<T>` is a lazy collection with `Add`, `Remove`, `Assign`, `Count` and enumeration. Both directions of an association stay consistent because:

- the singular property's setter updates the FK scalar and the old and new parents' collections, and
- the collection's `onAdd`/`onRemove` callbacks set or clear the child's singular property.

`Add` appends before invoking `onAdd`, and `Remove` removes before invoking `onRemove`, so the two directions re-enter each other safely and calling both is harmless. Rows loaded from the database populate the collection directly, without firing `onAdd`.

---

## API reference

### `DataContext : IDisposable`

| Member | Description |
|---|---|
| `DataContext(string connectionString)` | Creates and owns a SQL Server connection. Opened on first use. |
| `DataContext(IDbConnection connection, bool ownsConnection = false)` | Runs on a connection you supply, opening and closing it around each operation unless it is already open. The caller owns it unless `ownsConnection` is `true`. |
| `IDbConnection Connection { get; }` | The connection the context runs on. |
| `IDbTransaction Transaction { get; set; }` | The local transaction the context runs in. Assign one you began on `Connection`. |
| `TextWriter Log { get; set; }` | When set, receives every statement and parameter before execution. |
| `EntityTable<T> GetTable<T>()` | The table as an `IQueryable<T>`; queries on it are translated to SQL and run when enumerated. |
| `ITable GetTable(Type)` | The same table for a type known only at run time. |
| `MetaModel Mapping { get; }` | The mapping model: tables, types, columns, associations and `[Function]` methods. See [section 21](#21-the-mapping-model-and-creating-the-database). |
| `IEnumerable<T> Translate<T>(DbDataReader)` / `Translate(Type, DbDataReader)` / `IMultipleResults Translate(DbDataReader)` | Turn the rows of a reader you executed into entities or objects. |
| `bool DatabaseExists()` / `void CreateDatabase()` / `void DeleteDatabase()` | Check, create (with the tables of `Mapping`) or drop the database the connection names. |
| `IReadOnlyList<string> GetCreateDatabaseScript()` | The statements `CreateDatabase` runs to create the tables. |
| `protected internal IExecuteResult ExecuteMethodCall(this, method, args)` | The body of a `[Function]` procedure or scalar function method. See [section 20](#20-procedure-and-function-methods). |
| `protected internal IQueryable<T> CreateMethodCallQuery<T>(this, method, args)` | The body of a `[Function]` table-valued function method. |
| `protected virtual IDbConnection CreateServerConnection()` | The connection to `master` the database methods use. |
| `IDbCommand GetCommand(IQueryable)` | The command a query would run, without running it. |
| `bool DeferredLoadingEnabled { get; set; }` | Load navigation properties on first use (default `true`). |
| `DataLoadOptions LoadOptions { get; set; }` | Relationships loaded together with every query's results. |
| `protected virtual string FormatSelect(...)` | The layout of a translated SELECT (paging syntax); override for another database. |
| `protected virtual string FormatFunction(SqlFunction, args)` | The SQL of a string, date or Math function in a query; override for another database. |
| `IEnumerable<T> Query<T>(sql, parameters)` | Run a raw `SELECT` into tracked entities. |
| `ISingleResult<T> ExecuteSproc<T>(name, parameters)` | Run a stored procedure that returns rows into tracked entities. `ReturnValue` holds its RETURN value. |
| `IMultipleResults ExecuteSprocMultiple(name, parameters)` | Run a stored procedure that returns several result sets; read them in order with `GetResult<T>()`. |
| `IEnumerable<T> ExecuteFunction<T>(name, parameters)` | `SELECT * FROM name(@a, @b, ...)` into tracked entities. |
| `T ExecuteScalarFunction<T>(name, parameters)` | `SELECT name(@a, ...)`. |
| `T ExecuteScalar<T>(sql, parameters)` | Run scalar SQL. |
| `int ExecuteNonQuery(sprocName, parameters)` | Run a stored procedure with no result set; returns its RETURN value (0 if none). |
| `void InsertOnSubmit(BaseEntity)` / `InsertAllOnSubmit(IEnumerable<BaseEntity>)` | Queue inserts. |
| `void DeleteOnSubmit(BaseEntity)` / `DeleteAllOnSubmit(IEnumerable<BaseEntity>)` | Queue deletes of tracked entities. |
| `int ExecuteCommand(command, params object[])` | Run raw SQL with `{0}`-style parameters; returns the rows affected. |
| `IEnumerable<T> ExecuteQuery<T>(query, params object[])` | Run a raw `SELECT` with `{0}`-style parameters: into tracked entities for an entity type, into plain objects (columns matched to properties by name) for any other class, or the first column for a scalar type. |
| `IEnumerable ExecuteQuery(Type, query, params object[])` | The same for a type known only at run time. |
| `ChangeSet GetChangeSet()` | The entities the next `SubmitChanges()` would insert, update and delete. |
| `int CommandTimeout { get; set; }` | Seconds a command may run. The provider's default until set. |
| `void SubmitChanges()` | Flush inserts, updates and deletes, stopping at the first conflict. See [How it works](#how-it-works). |
| `virtual void SubmitChanges(ConflictMode)` | The same, choosing whether to stop at the first conflict or collect them all. Override it to add to every save. |
| `ChangeConflictCollection ChangeConflicts { get; }` | The conflicts found by the last `SubmitChanges`. `ResolveAll(RefreshMode)`, then save again. |
| `void Refresh(BaseEntity)` | Reload from the database and re-snapshot, discarding in-memory changes. Does nothing if the row is gone. |
| `void Refresh(RefreshMode, BaseEntity)` (also `params` and `IEnumerable` overloads) | Reconcile with the database in the given mode. Throws if the row is gone. |
| `void Attach(entity)` / `Attach(entity, asModified)` / `Attach(entity, original)` / `AttachAll(...)` | Track existing rows that this context did not load. See [section 16](#16-refresh-detach-and-attach). |
| `void Track / Detach(BaseEntity)` | Low-level change-tracking control. |
| `void BeginTransaction() / Commit() / Rollback()` | Explicit transaction control, with a transaction the context manages. |
| `void Dispose()` / `protected virtual void Dispose(bool)` | Release the connection and transaction. |

### Procedure results

| Type | Members |
|---|---|
| `OutputParameter<T>` | Pass as a parameter value for an `OUTPUT` parameter. `Value` (set after the call), `Size` (0 = the maximum for strings and binary). `new OutputParameter<T>(value)` makes it `INPUT/OUTPUT`. |
| `ISingleResult<T>` | `IEnumerable<T>` plus `ReturnValue`. |
| `IMultipleResults` | `GetResult<T>()` (the next result set), `ReturnValue`. |
| `IExecuteResult` | What `ExecuteMethodCall` returns: `ReturnValue` and `GetParameterValue(index)`. |
| `[Function(Name, IsComposable)]`, `[Parameter(Name, DbType)]`, `[ResultType(typeof(T))]` | Mark a context method as a procedure or function call. |

### `DataLoadOptions`

| Member | Description |
|---|---|
| `LoadWith<T>(p => p.Navigation)` | Load a `[ForeignKey]` reference or `EntitySet<T>` collection with every `T` a query returns. |
| `AssociateWith<T>(p => p.Collection.Where(...).OrderBy(...))` | Filter and order a collection loaded by `LoadWith`. |

### `EntityTable<T>`

`IQueryable<T>` (see [section 3](#3-read-data)) and `IListSource` (see [Data binding](#data-binding)) plus `Context`, `IsReadOnly`, `GetNewBindingList()`, `InsertOnSubmit`, `DeleteOnSubmit`, `InsertAllOnSubmit`, `DeleteAllOnSubmit`, `Attach`, `AttachAll`, `GetModifiedMembers(T)` (each changed column's `Member`, `CurrentValue` and `OriginalValue`) and `GetOriginalEntityState(T)`. It is also an `ITable` (the same members taking `object`) and an `ITable<T>`.

### `EntitySet<T>` / `EntityRef<T>`

| Type | Members |
|---|---|
| `EntitySet<T>` | `IList<T>` and `IList`: `Add`, `AddRange`, `Insert`, `Remove`, `RemoveAt`, `Clear`, the indexer, `Contains`, `IndexOf`, `CopyTo`, `Count`; also `Assign(IEnumerable<T>)`, `Load()`, `SetSource(IEnumerable<T>)`, `IsDeferred`, `HasLoadedOrAssignedValues` (never triggers a load), `GetNewBindingList()`, and the `CollectionChanged` and `ListChanged` events. Every addition runs `onAdd` and every removal `onRemove`. Constructors: `(onAdd, onRemove)` for a set the context gives its source when it loads the entity (empty otherwise), and `(loader, onAdd, onRemove)` for a set with a loader of its own. |
| `EntityRef<T>` | A struct, as in LINQ to SQL. `Entity` (get loads on first read, set assigns), `HasLoadedOrAssignedValue` (also as `HasLoadedValue`). Constructors: `(T entity)`, `(IEnumerable<T> source)`, `(EntityRef<T> entityRef)`, and `(Func<T> loader)` for a reference with a loader of its own. A field with no initializer is given its source by the context. |

### `BaseEntity`

| Member | Description |
|---|---|
| `DataContext DataContext` | The context that loaded the entity. Set automatically; used by lazy navigation. |

### Exceptions

| Type | When |
|---|---|
| `DuplicateKeyException` | `Attach` or `Track` of an entity whose key already belongs to a different tracked object. `Object` is the entity that was refused. |
| `ForeignKeyReferenceAlreadyHasValueException` | Thrown by your own entity code (as LINQ to SQL's generated code does) when a foreign key is set while its navigation property holds a value. |
| `InvalidOperationException` | Among others: `DeleteOnSubmit` of an entity the context does not track, `Attach` of one it already tracks, any change on a context with `ObjectTrackingEnabled = false`. |
| `ChangeConflictException` | An `UPDATE` affected zero rows, or a `DELETE` affected zero rows although the row still exists: the row was changed (or, for an update, deleted) since it was loaded. `dc.ChangeConflicts` has the details. |
| `SqlException` | Any database error (constraint violation, missing procedure and so on) propagates unchanged after the rollback and state restore. |

---

## Mapping rules and conventions

| Topic | Rule |
|---|---|
| Table name | `[Table("name", Schema = "schema")]` (or a dotted `[Table("schema.name")]`), otherwise the class name. |
| Column names | A property maps to the column named by `[Column("name")]`, or to the column with its own name. |
| Reading columns | Matched to properties by column name, case-insensitively. A column whose name is not a valid C# name (`Unit Price`) also matches a property without `[Column("name")]` once `.`, space and `-` become `_`. Unmatched columns are ignored. |
| Writing columns | Every table, schema and column name in generated SQL is quoted: `[dbo].[Order]`, `[Group]`. Reserved words and names with spaces work. Hand-written SQL (`Query`, `ExecuteCommand`, ...) is sent as you wrote it. |
| `NULL` | Loaded as `null`, replacing any initializer on the property (`= ""`, `= Guid.Empty`). Use `Nullable<T>` (`int?`) or reference types for nullable columns: a `NULL` in a column mapped to a non-nullable value type (`int`, `bool`, `DateTime`) throws `InvalidOperationException`, as LINQ to SQL does. |
| Types | Values are assigned directly from SqlClient. A property's type must match what the column returns: `int` to `int`, `bigint` to `long`, `smallint` to `short`, `tinyint` to `byte`, `bit` to `bool`, `decimal`/`money` to `decimal`, `float` to `double`, `real` to `float`, `date`/`datetime`/`datetime2` to `DateTime`, `uniqueidentifier` to `Guid`, `(n)varchar`/`(n)char`/`xml` to `string`, `varbinary`/`rowversion` to `byte[]`. Nullable wrappers are fine. There is no automatic conversion, so a mismatch throws at load time. |
| Key detection | `[Key]` properties. Legacy fallback: `{TypeName}_ID`. |
| Insert key handling | See the table in [section 5](#5-insert-rows). |
| Parameter names | Generated `WHERE` parameters are `@key_<Column>` and `@concurrency_<Column>`. Procedure parameters are `@<Property>`. |

---

## Limitations

Serios.Core is deliberately small. Know these before adopting it.

- **Query translation covers LINQ to SQL's operators, with a few gaps.** See the tables in [section 3](#3-read-data). Not translated: a projection used as a derived table that holds whole entities (after `Take`, in a `Union`), `SelectMany` over a collection with its own `Skip`/`Take`, and comparer overloads. Use `ExecuteQuery<T>` with SQL for those.
- **Compiled queries are translated on each call.** LINQ to SQL caches the translation; Serios cannot, because its SQL depends on the argument values (a `null` becomes `IS NULL`, a list becomes an `IN` list of its length).
- **SQL Server dialect only.** `DataContext` accepts any `IDbConnection`, but the SQL it generates is T-SQL (`@parameters`, `SCOPE_IDENTITY()`, `SELECT * FROM function(...)`), and a `rowversion` token is a SQL Server concept. Other databases need compatible syntax. There is no dialect layer yet.
- **Single-table inheritance only.** A hierarchy maps to one table; there is no table-per-type mapping, as in LINQ to SQL.
- **Ordering reads navigation properties.** Rows related through a `[ForeignKey]` navigation, or a parent's collection, are ordered against each other. Rows related only through a scalar FK column, with no navigation property on either side, are not: inserts run first, then updates, then deletes, each in the order they were registered or loaded.
- **Updates run before deletes.** This is LINQ to SQL's order. Freeing a unique value by deleting one row and giving that value to another row in the same `SubmitChanges()` therefore fails on the unique constraint; save the delete first.
- **Cycles are rejected.** Two new entities that refer to each other, or a new row that refers to itself and has a database-generated key, cannot be inserted in one call. Save one side first, then link and save again.
- **Reachability follows `[ForeignKey]` references and `EntitySet<T>` collections only**, through the field behind the property (see [section 8](#8-create-a-parent-and-its-children-together)). A navigation property with a hand-written getter and no recognisable backing field is not followed on a loaded entity.
- **Generated columns are read back after a save** (one extra `SELECT` per saved entity that has a `[Timestamp]` or `[DatabaseGenerated]` column), so the same instance can be saved again.
- **Concurrency checks need column types Serios cannot see.** Values are compared in SQL with `=`. Mark columns SQL Server cannot compare (`xml`, `text`, `ntext`, `image`, spatial types) `[UpdateCheck(UpdateCheck.Never)]`, and legacy `datetime` columns `[Column(TypeName = "datetime")]`. A `[Timestamp]` version column avoids both.
- **`Refresh(BaseEntity)` is lenient, `Refresh(RefreshMode, BaseEntity)` is not.** The first quietly does nothing when the row is gone, as it always has; the second throws, as LINQ to SQL does.
- **Caller-managed transactions** are not covered by the automatic in-memory restore. See [section 10](#10-transactions-and-the-unit-of-work).
- **Synchronous database access.** The async members only wrap your own awaited code.
- **Not thread-safe.** One `DataContext` per unit of work.

---

## Upgrading to 3.0

- `GetTable<T>()` is now a deferred `IQueryable<T>`: it no longer loads the table when called, and each enumeration runs the query again. `EntityTable<T>`'s in-memory `Count` property and `Any`, `FirstOrDefault`, `SingleOrDefault` and `ToList` methods are gone; the LINQ operators of the same names (`Count()`, `Any(...)`, ...) now run in the database. A call that relied on the table being loaded by `GetTable<T>()` alone needs `.ToList()`.
- A condition in a `GetTable<T>()` query that SQL cannot express now throws `NotSupportedException` instead of running in memory. Put `AsEnumerable()` before it to keep it in memory.
- `ExecuteSproc<T>` returns `ISingleResult<T>` (still an `IEnumerable<T>`), and `ExecuteNonQuery` returns the procedure's RETURN value instead of `void`.
- `BaseEntity.DataContext` is `null` while `DeferredLoadingEnabled` is false, including for every entity of a context with `ObjectTrackingEnabled = false`, so navigation properties of untracked entities no longer load on first use (as in LINQ to SQL).
- `EntityRef<T>` is a struct, as in LINQ to SQL. A field declared `EntityRef<T>?` and initialised with `??=` no longer compiles: declare it `private EntityRef<T> _x;`, read `_x.Entity` and assign `_x.Entity = value` (see [section 1](#1-define-entities)). Its loader is optional: the context gives it one when it loads the entity.
- `new EntitySet<T>(onAdd, onRemove)` is no longer an already-loaded set: the context gives it its source when it loads the entity, and it starts empty otherwise. A set with a loader of its own is unchanged.
- When a row is loaded or refreshed, a column's value is written to the field behind the property when Serios finds one (see [What counts as a column](#what-counts-as-a-column)), so property setters no longer run during a load.
- `GetTable<T>()` returns the same table object each time. `Single(x => x.Key == value)` and the like return a tracked row without a query. `DateTime.Now`, `UtcNow` and `Today` in a query read the server's clock. The log uses LINQ to SQL's format, and translated queries name their parameters `@p0`, `@p1`, ... .

## Upgrading to 2.0

- Mapping uses `System.ComponentModel.DataAnnotations` (`[Key]`, `[Table]`, `[ForeignKey]`, `[ConcurrencyCheck]`, `[DatabaseGenerated]`). Delete the old `PrimaryKeyAttribute`, `TableAttribute`, `ForeignKeyAttribute` and `ConcurrencyCheckAttribute` files.
- `BaseEntity` no longer has an `Id` property.
- Identity map: `GetTable`/`Query`/`Find` now return the same instance for the same row.
- Pending inserts keep registration order (parents still go before children that reference them).

## Testing

`dotnet test` runs the xUnit suite in `Serios.Core.Tests` against in-memory SQLite (a test context overrides `GetGeneratedKeySql`). CI (`.github/workflows/ci.yml`) builds both target frameworks, runs the tests and packs the NuGet package.

---

## Troubleshooting

| Symptom | Likely cause and fix |
|---|---|
| An entity still shows old values after the row was changed elsewhere and queried again | That is by design: a context never refreshes an object it has already handed out. Call `dc.Refresh(entity)`, or load it in a new `DataContext`. |
| `ChangeConflictException` on a save you did not expect | The row really was changed since you loaded it: look at `dc.ChangeConflicts[0].MemberConflicts` to see which column and by how much. If it lists a column nobody changed, the comparison itself is failing: a `datetime` column without `[Column(TypeName = "datetime")]`, a column a trigger or default maintains that is not marked `[DatabaseGenerated(Computed)]`, or an entity loaded from a partial result set. If `MemberConflicts` is empty and `IsDeleted` is false, a checked column cannot be compared reliably (for example `float` values that do not round-trip); mark it `[UpdateCheck(UpdateCheck.Never)]`. |
| `The data types xml and ... are incompatible in the equal to operator` (or the same for `text`, `ntext`, `image`) | The column is being concurrency-checked and SQL Server cannot compare it. Mark the property `[UpdateCheck(UpdateCheck.Never)]`. |
| `Cannot insert explicit value for identity column...` | The key is marked `[DatabaseGenerated(DatabaseGeneratedOption.None)]` (or is a `Guid`/`string`) but the column is `IDENTITY`. Use plain `[Key]`, or `[DatabaseGenerated(DatabaseGeneratedOption.Identity)]`. |
| `Cannot insert the value NULL into column '...ID'` | The key is **not** an identity column but is an `int`/`long` marked plain `[Key]`, so it is left out of the `INSERT`. Add `[DatabaseGenerated(DatabaseGeneratedOption.None)]` and assign the value. |
| `InvalidOperationException`: *Value of member 'X' of an object of type 'Entity' changed. A member defining the identity of the object cannot be changed* | A `[Key]` property was assigned after the entity was loaded. Keys cannot be updated in place: set the property back to its loaded value, or `DeleteOnSubmit` the entity and `InsertOnSubmit` a new one with the new key. |
| `Invalid column name 'X'` | A scalar property that is not a column is being written, or a property name differs from its column name. Rename it to match the column, or mark it `[NotMapped]` if it is not a column at all. |
| A property is never saved or loaded | Its type is not a scalar one (a collection, a dictionary, `object`, a class or struct of your own), so it is not treated as a column. If it really is a column, mark it `[Column]`. |
| `InvalidOperationException`: *Column 'X' is NULL, but Entity.X is of type Int32, a non-nullable value type* | The column allows `NULL` but the property cannot hold it. Declare the property as `Nullable<T>` (`int?`, `bool?`, `DateTime?`), or make the column `NOT NULL`. |
| `InvalidCastException` / `ArgumentException` while loading | A property's CLR type does not match the column's SQL type. See the [type table](#mapping-rules-and-conventions). |
| `Procedure or function ... expects parameter '@X'` | A stored-procedure override's parameter names must match property names, and the update procedure must give defaults to unchanged columns. |
| `Violation of PRIMARY KEY/UNIQUE ... constraint` when retrying a failed save | You are inside a caller-managed transaction, and the inserts from the failed attempt are still pending in it. Call `Rollback()` before retrying. |
| A foreign key violation when deleting | Deletes are ordered through `[ForeignKey]` navigation properties. For rows related only through a scalar FK column, register child `DeleteOnSubmit` calls before their parents. Rows that still refer to the deleted row and are not themselves being deleted or moved will always fail. |
| `InvalidOperationException`: *A cycle was detected in the set of changes* | The pending changes depend on each other in a loop, for example two new entities that refer to each other. Save one side first, then link them and save again. |
| `The certificate chain was issued by an authority that is not trusted` | Add `TrustServerCertificate=True` to the connection string (a development convenience; use a trusted certificate in production). |
| Build error: *"Assets file ... doesn't have a target for 'net472'"* | The restore output is stale or failed. Delete `bin` and `obj`, then restore with `msbuild -t:Restore -p:RestoreForce=true` (or Visual Studio, Restore NuGet Packages) and rebuild. |

---

## Building from source

Prerequisites: Visual Studio 2022 (or the .NET SDK 8 or later) and the .NET Framework 4.7.2 targeting pack.

```powershell
git clone https://github.com/MaroisConsulting/Serios.Core.git
cd Serios.Core
dotnet build Serios.Core.sln -c Release
```

Output is produced per target framework under `Serios.Core\bin\Release\net8.0\` and `...\net472\`.

**Compatibility rules for contributors.** The library multi-targets .NET Framework 4.7.2, with `LangVersion` 10. Avoid:

- `System.Index` / range operators (`word[^1]`, `x[1..]`), and use `word[word.Length - 1]`,
- deconstructing `KeyValuePair` (`foreach (var (k, v) in dict)`), and use `.Key` / `.Value`.

---

## Project layout

```
Serios.Core/
├── Serios.Core.sln
└── Serios.Core/
    ├── DataContext.cs                  Connection, tracking, SubmitChanges, SQL generation, procedure/function execution
    ├── BaseEntity.cs                   Entity base class: snapshot, dirty detection, key and column discovery
    ├── EntityTable.cs                  The queryable table wrapper returned by GetTable<T>()
    ├── EntityRef.cs                    Lazy single-entity reference (a struct)
    ├── DataBindingList.cs              The binding lists tables and queries give data binding
    ├── StorageAttribute.cs             [Storage]
    ├── OtherKeyAttribute.cs            [OtherKey]
    ├── ForeignKeyReferenceAlreadyHasValueException.cs
    ├── EntitySet.cs                    Lazy entity collection with onAdd/onRemove fix-up
    ├── UnitOfWork.cs / IUnitOfWork.cs  Transaction and save orchestration
    ├── EntityMapping.cs                Reads the mapping attributes (table name, key, generated, version, update check, column type)
    ├── EntityMetadata.cs               Per-type mapping cache: columns, keys, foreign keys, collections
    ├── InheritanceMappingAttribute.cs  [InheritanceMapping] and [Discriminator]
    ├── InheritanceInfo.cs              Reads a single-table inheritance hierarchy
    ├── OutputParameter.cs              OUTPUT and INPUT/OUTPUT procedure parameters
    ├── FunctionResults.cs              ISingleResult<T>, IMultipleResults, IExecuteResult
    ├── FunctionAttribute.cs            [Function], [Parameter], [ResultType]
    ├── FunctionTable.cs                The composable query of a table-valued function
    ├── ITable.cs                       ITable, ITable<T>, ModifiedMemberInfo
    ├── MetaModel.cs                    DataContext.Mapping: MetaModel, MetaTable, MetaType, MetaDataMember, MetaAssociation, MetaFunction
    ├── DataContext.Api.cs              GetTable(Type), ExecuteQuery(Type), Translate, ExecuteMethodCall, CreateMethodCallQuery
    ├── DataContext.Database.cs         CreateDatabase, DeleteDatabase, DatabaseExists
    ├── DataContext.Queryable.cs        Running LINQ queries, deferred loading, load options
    ├── QueryProvider.cs                The IQueryable provider and the LINQ-to-SQL translator
    ├── QueryTranslator.Sql.cs          Writes the SQL of a query: joins, conditions, functions, subqueries
    ├── SqlFunction.cs                  The functions FormatFunction writes per database
    ├── SqlMethods.cs                   SqlMethods.Like and DateDiff*
    ├── CompiledQuery.cs                CompiledQuery.Compile
    ├── DataContext.Overrides.cs        InsertX / UpdateX / DeleteX overrides and ExecuteDynamic*
    ├── ChangeAction.cs                 The argument of OnValidate
    ├── DeleteOnNullAttribute.cs        [DeleteOnNull]
    ├── DataLoadOptions.cs              LoadWith and AssociateWith
    ├── UpdateCheck.cs                  UpdateCheck enum and [UpdateCheck]
    ├── ConflictMode.cs / RefreshMode.cs
    ├── ChangeConflictException.cs
    ├── ChangeConflictCollection.cs     DataContext.ChangeConflicts
    ├── DuplicateKeyException.cs
    ├── ObjectChangeConflict.cs         One entity in conflict
    ├── MemberChangeConflict.cs         One column of a conflict
    ├── InsertProcedureAttribute.cs     [InsertProcedure]
    ├── UpdateProcedureAttribute.cs     [UpdateProcedure]
    └── DeleteProcedureAttribute.cs     [DeleteProcedure]
```

---

## License

Released under the [MIT License](LICENSE).

*Serios.Core is maintained by [Marois Consulting](https://github.com/MaroisConsulting).*
