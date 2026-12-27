using System.Collections.Immutable;
using D3Fragments.Analyzers.Common;
using D3Fragments.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace D3Fragments.Analyzers.Rules;

// DFR0012: 保存・トランザクション操作 / DFR0013: エンティティに対する Update・Attach / DFR0014: リポジトリでの変更追跡の無効化
// DFR0020: リポジトリで ExecuteImmediateAsync を経由しない即時の操作（ExecuteUpdate・ExecuteDelete・ExecuteSql*）
// DFR0021: DeletionToken を経由しない集約の Remove・RemoveRange
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PersistenceApiAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> DbContextSaveMethods = ImmutableHashSet.Create("SaveChanges", "SaveChangesAsync");

    private static readonly ImmutableHashSet<string> DatabaseTransactionMethods = ImmutableHashSet.Create(
        "BeginTransaction", "BeginTransactionAsync", "CommitTransaction", "CommitTransactionAsync", "RollbackTransaction", "RollbackTransactionAsync");

    private static readonly ImmutableHashSet<string> TransactionMethods = ImmutableHashSet.Create("Commit", "CommitAsync", "Rollback", "RollbackAsync");

    private static readonly ImmutableHashSet<string> UpdateMethods = ImmutableHashSet.Create("Update", "UpdateRange", "Attach", "AttachRange");

    private static readonly ImmutableHashSet<string> RemoveMethods = ImmutableHashSet.Create("Remove", "RemoveRange");

    private static readonly ImmutableHashSet<string> NoTrackingMethods = ImmutableHashSet.Create("AsNoTracking", "AsNoTrackingWithIdentityResolution");

    private static readonly ImmutableHashSet<string> BulkMethods = ImmutableHashSet.Create("ExecuteUpdate", "ExecuteUpdateAsync", "ExecuteDelete", "ExecuteDeleteAsync");

    // 保存・トランザクション操作を許可するモジュールレイヤー
    private static readonly ImmutableHashSet<ModuleLayerType> PersistenceControlLayers = ImmutableHashSet.Create(
        ModuleLayerType.Application_PipelineBehavior, ModuleLayerType.Infrastructure_DbContext, ModuleLayerType.Infrastructure_UnitOfWork);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.DFR0012, DiagnosticDescriptors.DFR0013, DiagnosticDescriptors.DFR0014, DiagnosticDescriptors.DFR0020, DiagnosticDescriptors.DFR0021);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var knownTypes = KnownTypes.Create(start.Compilation);
            var architectureLayers = new ArchitectureLayerResolver(knownTypes);
            if (architectureLayers.Resolve(start.Compilation.Assembly) == ArchitectureLayerType.None)
            {
                return;
            }

            var moduleLayers = new ModuleLayerResolver(knownTypes, architectureLayers);
            start.RegisterOperationAction(c => AnalyzeInvocation(c, knownTypes, moduleLayers), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, KnownTypes knownTypes, ModuleLayerResolver moduleLayers)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var from = context.ContainingSymbol as INamedTypeSymbol ?? context.ContainingSymbol.ContainingType;
        if (from is null)
        {
            return;
        }

        var fromLayer = moduleLayers.Resolve(from);
        var location = invocation.Syntax.GetLocation();
        var methodName = method.ContainingType.Name + "." + method.Name;

        if (IsPersistenceControl(method, knownTypes) && (fromLayer is not { } layer || !PersistenceControlLayers.Contains(layer)))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.DFR0012, location, from.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat), methodName));
        }

        if (UpdateMethods.Contains(method.Name) && TargetTypes(invocation, knownTypes).FirstOrDefault(t => t.InheritsFrom(knownTypes.EntityBase)) is { } entity)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.DFR0013, location, methodName, entity.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }

        if (RemoveMethods.Contains(method.Name) && !RemovesTokenEntity(invocation, knownTypes)
            && FindRemovedAggregate(invocation, knownTypes) is { } aggregate)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.DFR0021, location, methodName, aggregate.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }

        if (fromLayer == ModuleLayerType.Infrastructure_RepositoryImplementation && DisablesTracking(invocation, knownTypes))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.DFR0014, location, from.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat), method.Name));
        }

        if (fromLayer == ModuleLayerType.Infrastructure_RepositoryImplementation && IsImmediateOperation(method, knownTypes) && !IsInsideExecuteImmediate(invocation, knownTypes))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.DFR0020, location, from.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat), method.Name));
        }
    }

    private static bool IsImmediateOperation(IMethodSymbol method, KnownTypes knownTypes) =>
        (BulkMethods.Contains(method.Name) && SymbolEqualityComparer.Default.Equals(method.ContainingType, knownTypes.EntityFrameworkQueryableExtensions))
        || (method.Name.StartsWith("ExecuteSql", StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(method.ContainingType, knownTypes.RelationalDatabaseFacadeExtensions));

    // RepositoryBase.ExecuteImmediateAsync の引数のラムダの中（入れ子のラムダを含む）での呼び出しかどうか。
    // ラムダから呼んだ別のメソッドの中の呼び出しは判定できない
    private static bool IsInsideExecuteImmediate(IOperation operation, KnownTypes knownTypes)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is not IAnonymousFunctionOperation lambda)
            {
                continue;
            }

            var argument = lambda.Parent is IDelegateCreationOperation creation ? creation.Parent : lambda.Parent;
            if (argument?.Parent is IInvocationOperation { TargetMethod: { Name: "ExecuteImmediateAsync" } target }
                && SymbolEqualityComparer.Default.Equals(target.ContainingType.OriginalDefinition, knownTypes.RepositoryBase))
            {
                return true;
            }
        }
        return false;
    }

    // 拡張メソッドは第1引数の型、それ以外は宣言している型をレシーバーの型とする
    private static ITypeSymbol ReceiverType(IMethodSymbol method) =>
        method.IsExtensionMethod && method.Parameters.Length > 0 ? method.Parameters[0].Type : method.ContainingType;

    private static bool IsPersistenceControl(IMethodSymbol method, KnownTypes knownTypes)
    {
        var receiver = ReceiverType(method);
        return (!method.IsStatic && receiver.Implements(knownTypes.IUnitOfWork))
            || (DbContextSaveMethods.Contains(method.Name) && receiver.InheritsFrom(knownTypes.DbContext))
            || (DatabaseTransactionMethods.Contains(method.Name) && receiver.InheritsFrom(knownTypes.DatabaseFacade))
            || (TransactionMethods.Contains(method.Name) && receiver.Implements(knownTypes.IDbContextTransaction));
    }

    // Remove(token.Entity) の形かどうか。変数に代入した値や RemoveRange の要素は追跡しない
    private static bool RemovesTokenEntity(IInvocationOperation invocation, KnownTypes knownTypes)
    {
        if (invocation.TargetMethod.Name != "Remove" || invocation.Arguments.Length != 1)
        {
            return false;
        }

        var value = invocation.Arguments[0].Value;
        var operand = value is IConversionOperation conversion ? conversion.Operand : value;
        return operand is IPropertyReferenceOperation { Property: { Name: "Entity" } property }
            && SymbolEqualityComparer.Default.Equals(property.ContainingType.OriginalDefinition, knownTypes.DeletionToken);
    }

    // Remove・RemoveRange の対象が集約ルートの型、または集約ルートに制約された型引数の場合、その型を返す
    private static ITypeSymbol? FindRemovedAggregate(IInvocationOperation invocation, KnownTypes knownTypes)
    {
        var targets = TargetTypes(invocation, knownTypes).ToList();
        if (targets.Count == 0)
        {
            return null;
        }

        // IEnumerable<T> の要素を調べるのは1段だけにする。制約の中でも調べると T : IEnumerable<T> で無限に再帰する
        return targets
            .Concat(CollectionExpressionTypes(invocation))
            .Select(t => t is INamedTypeSymbol named && IsEnumerableOfT(named) ? named.TypeArguments[0] : t)
            .FirstOrDefault(t => IsAggregate(t, knownTypes));
    }

    // 型引数どうしの循環はコンパイルエラーになるため、制約を辿る再帰は必ず終わる
    private static bool IsAggregate(ITypeSymbol type, KnownTypes knownTypes) =>
        type is ITypeParameterSymbol parameter
            ? parameter.ConstraintTypes.Any(t => IsAggregate(t, knownTypes))
            : type.InheritsFrom(knownTypes.AggregateRoot);

    // 引数のコレクション式（[a, .. b]）の要素の型を返す。式全体の型は引数の型（object のコレクション）になるため、要素の式から調べる
    private static IEnumerable<ITypeSymbol> CollectionExpressionTypes(IInvocationOperation invocation) =>
        invocation.Arguments
            .Select(a => (a.Syntax as ArgumentSyntax)?.Expression)
            .OfType<CollectionExpressionSyntax>()
            .SelectMany(c => c.Elements)
            .Select(e => e switch
            {
                ExpressionElementSyntax element => element.Expression,
                SpreadElementSyntax spread => spread.Expression,
                _ => null,
            })
            .OfType<ExpressionSyntax>()
            .SelectMany(e => WithElementType(invocation.SemanticModel?.GetTypeInfo(e).Type));

    // DbSet・DbContext のメソッドの対象の型を返す。それ以外の型のメソッドの場合は空
    private static IEnumerable<ITypeSymbol> TargetTypes(IInvocationOperation invocation, KnownTypes knownTypes)
    {
        var method = invocation.TargetMethod;
        var receiver = ReceiverType(method);
        if (receiver.FindBaseType(knownTypes.DbSet) is { } dbSet)
        {
            return [dbSet.TypeArguments[0]];
        }

        if (receiver.InheritsFrom(knownTypes.DbContext))
        {
            // 非ジェネリックのオーバーロード（object 型の引数）は、実引数の静的な型で判定する
            return method.IsGenericMethod
                ? method.TypeArguments
                : invocation.Arguments.SelectMany(a => ArgumentTypes(a.Value));
        }

        return [];
    }

    private static IEnumerable<ITypeSymbol> ArgumentTypes(IOperation value)
    {
        var operand = value is IConversionOperation conversion ? conversion.Operand : value;
        if (operand is IArrayCreationOperation { Initializer: { } initializer })
        {
            return initializer.ElementValues.SelectMany(ArgumentTypes);
        }

        return WithElementType(operand.Type);
    }

    // 配列は要素の型、コレクションはその型と要素の型を返す
    private static IEnumerable<ITypeSymbol> WithElementType(ITypeSymbol? type) =>
        type switch
        {
            IArrayTypeSymbol array => [array.ElementType],
            INamedTypeSymbol named when named.AllInterfaces.FirstOrDefault(IsEnumerableOfT) is { } enumerable => [named, enumerable.TypeArguments[0]],
            { } other => [other],
            null => [],
        };

    private static bool IsEnumerableOfT(INamedTypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T;

    private static bool DisablesTracking(IInvocationOperation invocation, KnownTypes knownTypes)
    {
        var method = invocation.TargetMethod;
        if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, knownTypes.EntityFrameworkQueryableExtensions))
        {
            return false;
        }

        if (NoTrackingMethods.Contains(method.Name))
        {
            return true;
        }

        // AsTracking(QueryTrackingBehavior) は定数で TrackAll（0）以外を指定した場合のみ対象とする
        return method.Name == "AsTracking"
            && invocation.Arguments.Any(a => a.Value.Type?.TypeKind == TypeKind.Enum && a.Value.ConstantValue is { HasValue: true, Value: not 0 });
    }
}
