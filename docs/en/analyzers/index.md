# D3Fragments analyzers

D3Fragments.Analyzers detects code that deviates from the design and implementation guidelines recommended for D3Fragments, and reports it as warnings at build time.

## Setup

To apply D3Fragments.Analyzers, follow the steps below.

### Add the analyzer reference

Add the following reference to each project.

To add it with the dotnet command, run the following command.

```bash
dotnet add package Sashimi343.D3Fragments.Analyzers
```

To write it directly in the csproj, add the following element.

```csproj
<ItemGroup>
  <PackageReference Include="Sashimi343.D3Fragments.Analyzers">
    <PrivateAssets>all</PrivateAssets>
    <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
  </PackageReference>
</ItemGroup>
```

### Set the assembly architecture layer

In `AssemblyInfo.cs` of each project that uses D3Fragments.Analyzers, specify the architecture layer to which the assembly belongs.
`ArchitectureLayerAttribute` is included in the D3Fragments package (`Sashimi343.D3Fragments`), so each project must reference the D3Fragments package.
For details on architecture layers, see [Architecture](../guide/01-architecture.md).

The architecture layer is one of the following.

| Architecture layer                     | Value                                  |
| :------------------------------------- | :------------------------------------- |
| Presentation layer (user interface layer) | `ArchitectureLayerType.Presentation` |
| Application layer                      | `ArchitectureLayerType.Application`    |
| Domain layer                           | `ArchitectureLayerType.Domain`         |
| Infrastructure layer                   | `ArchitectureLayerType.Infrastructure` |

If the assembly implements multiple architecture layers, combine multiple `ArchitectureLayerType` values with `|`.

The following is an example of `AssemblyInfo.cs`.

```csharp
using D3Fragments;

[assembly: ArchitectureLayer(ArchitectureLayerType.Application | ArchitectureLayerType.Domain)]
```

## Rules

| Rule ID and warning | Description |
|---|---|
| [DFR0001: Architecture reference violation (project reference)](DFR0001.md) | A dependency between projects is inappropriate. An assembly with a higher level of abstraction should not depend on an assembly with a lower level of abstraction. |
| [DFR0002: Architecture reference violation (module reference)](DFR0002.md) | A dependency between modules (classes and interfaces) is inappropriate. |
| [DFR0003: Entity classes should not have public setters](DFR0003.md) | An entity class defines a public setter. The state of an entity should be changed through operations, and overwriting values with public setters is not recommended. |
| [DFR0004: Do not define repository methods that retrieve part of an aggregate](DFR0004.md) | The return type of a repository method is a part of the aggregate instead of the aggregate root type. Repository methods must retrieve data in units of aggregate roots. |
| [DFR0005: Do not define repository methods that update part of an aggregate](DFR0005.md) | A part of an aggregate is used as a parameter type of a repository method. Such a method allows partial updates of an aggregate and can break its consistency, so do not implement it. |
| [DFR0006: Do not expose constructors of TypeSafeEnum types outside the class](DFR0006.md) | The accessibility of a constructor of a class that inherits `TypeSafeEnum<TSelf, TKey>` is not private. Exposing the constructor outside the class allows unintended values to be created, so avoid exposing it. |
| [DFR0007: Specify the declaring type itself for the self-referencing type parameter TSelf](DFR0007.md) | A type other than the declaring class itself is specified for a self-referencing type parameter `TSelf` such as that of `TypeSafeEnum<TSelf, TKey>`. An invalid cast exception occurs at run time. |
| [DFR0008: Define TypeSafeEnum values as static readonly fields](DFR0008.md) | A value of `TypeSafeEnum<TSelf, TKey>` is defined by something other than a static readonly field. An exception due to a duplicate value definition or a replacement of a value can occur. |
| [DFR0009: Entities should not expose mutable collections](DFR0009.md) | An entity class exposes a mutable collection. Even if the setter is not public, the state of the entity can be changed from outside through collection operations. |
| [DFR0010: Value objects should not have public setters](DFR0010.md) | A value object defines a public setter. Value objects should be immutable. |
| [DFR0011: Controllers should not inject domain classes through the constructor](DFR0011.md) | A controller injects a domain class (such as a domain service) through its constructor. Controllers should call the application layer through `IRequestExecutor<TRequest, TResponse>`. |
| [DFR0012: Do not save changes or control transactions outside pipeline behaviors](DFR0012.md) | A class other than a pipeline behavior, a DbContext, or a Unit of Work saves changes or controls a transaction. Pipeline behaviors should save changes and control transactions as a whole. |
| [DFR0013: Do not call Update or Attach for entities](DFR0013.md) | EF Core's `Update` or `Attach` is called for an entity. An entity whose key is already set is treated as an existing row, and child entities may not be saved correctly. |
| [DFR0014: Do not disable change tracking in repositories](DFR0014.md) | A repository disables change tracking with `AsNoTracking()` or a similar method. Changes made to the retrieved aggregate may be lost without any error. |
| [DFR0015: Override AggregateQuery in repositories of aggregates that contain child entities](DFR0015.md) | A repository of an aggregate that contains child entities does not override `AggregateQuery`. The default `AggregateQuery` does not load child entities, which can break the consistency of the aggregate. |
| [DFR0016: Request types should implement exactly one of ICommand and IQuery](DFR0016.md) | A request type implements neither or both of a command interface and a query interface. Whether its changes are saved cannot be told from the type, and registering its handler throws an exception. |
| [DFR0017: Do not call SignInManager methods that write to the database and the cookies together](DFR0017.md) | A method of ASP.NET Core Identity's `SignInManager` that writes to the database and operates on cookies in one call is called. The database writes should be done in a command, and the cookies should be issued in the presentation layer. |
| [DFR0018: Use IIsolatedRequestExecutor to execute a command from a handler](DFR0018.md) | A command handler or a before-commit domain event handler injects an `IRequestExecutor<TRequest, TResponse>` that executes a command in the same scope. Saving the inner command also saves the changes that the caller has not saved yet. |
| [DFR0019: Query handlers should not execute commands](DFR0019.md) | A query handler injects an `IRequestExecutor<TRequest, TResponse>` or `IIsolatedRequestExecutor<TRequest, TResponse>` that executes a command. A query, which should only read data, updates the database. |
| [DFR0020: Execute immediate operations in repositories through ExecuteImmediateAsync](DFR0020.md) | A repository calls `ExecuteUpdate`, `ExecuteDelete`, `ExecuteSql*`, or `GetDbConnection` without going through `ExecuteImmediateAsync`. The operation runs before the pending changes are saved, and outside a transaction it is committed at once. |
| [DFR0021: Delete aggregates through DeletionToken](DFR0021.md) | EF Core's `Remove` or `RemoveRange` is called directly for an aggregate root. The deletion rules of the aggregate are not checked, so an aggregate that must not be deleted may be deleted. |
