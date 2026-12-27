using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace WidgetRail.Authoring;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WidgetAuthorAnalyzer : DiagnosticAnalyzer
{
    private static DiagnosticDescriptor Rule(string id, string title, string message) =>
        new(id, title, message, "WidgetRail", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor Closure = Rule("WR1001", "Unstable command capture",
        "A local capture can discard queued input on redraw. Use Bind with an immutable target or a stable method.");
    private static readonly DiagnosticDescriptor AsyncVoid = Rule("WR1002", "Unawaitable command",
        "The widget queue cannot await async void. Return Task or use CancellationToken and ValueTask.");
    private static readonly DiagnosticDescriptor RenderOwner = Rule("WR1003", "Repeated state construction",
        "Render recreates the state owner. Create it once and render its current value.");
    private static readonly DiagnosticDescriptor MutableTarget = Rule("WR1004", "Late command target",
        "This click reads a mutable field when executed. Use Bind to keep the displayed target, or a method for intentional live reads.");
    private static readonly DiagnosticDescriptor Admission = Rule("WR1005", "Busy state before unchecked admission",
        "Check IsAccepted and recover if admission fails, or derive busy state from Operations.IsBusy.");
    private static readonly DiagnosticDescriptor RenderWork = Rule("WR1006", "Detached work during rendering",
        "Render may run repeatedly. Start this work from a lifecycle callback or command with an explicit owner.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Closure, AsyncVoid, RenderOwner, MutableTarget, Admission, RenderWork];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            var widget = start.Compilation.GetTypeByMetadataName("WidgetRail.WidgetSdk.Widget");
            var ui = start.Compilation.GetTypeByMetadataName("WidgetRail.WidgetSdk.UI");
            if (widget is null || ui is null) return;
            start.RegisterOperationAction(c =>
            {
                var call = (IInvocationOperation)c.Operation;
                var target = call.TargetMethod;
                bool Is(INamedTypeSymbol type) => SymbolEqualityComparer.Default.Equals(target.ContainingType, type);
                void Report(DiagnosticDescriptor rule, SyntaxNode syntax) =>
                    c.ReportDiagnostic(Diagnostic.Create(rule, syntax.GetLocation()));

                if ((Is(ui) && target.Name is "Button" or "IconButton" or "ActionSurface" or "Switch"
                    or "Slider" or "TextEntry" or "SensitiveTextEntry" or "Select") || (Is(widget) && target.Name == "Bind"))
                {
                    foreach (var arg in call.Arguments)
                    {
                        if (arg.Value is not IDelegateCreationOperation d) continue;
                        if (d.Target is IMethodReferenceOperation { Method: { IsAsync: true, ReturnsVoid: true } } ||
                            d.Target is IAnonymousFunctionOperation { Symbol: { IsAsync: true, ReturnsVoid: true } })
                            Report(AsyncVoid, arg.Syntax);
                        else if (d.Target is IAnonymousFunctionOperation fn && fn.Syntax is LambdaExpressionSyntax lambda)
                        {
                            var model = c.Compilation.GetSemanticModel(lambda.SyntaxTree);
                            // Nested lambdas may capture the edit parameter after invocation.
                            // Only locals from outside the control create a fresh binding.
                            if (model.AnalyzeDataFlow(lambda) is { Succeeded: true } flow && flow.CapturedInside.Any(s =>
                                (s is ILocalSymbol || s is IParameterSymbol { IsThis: false }) &&
                                !s.Locations.Any(loc => loc.SourceTree == lambda.SyntaxTree && lambda.Span.Contains(loc.SourceSpan))))
                                Report(Closure, lambda);
                            else if (Is(ui) && fn.Symbol.Parameters.Length == 0 &&
                                lambda.Body is InvocationExpressionSyntax invoke &&
                                model.GetOperation(invoke, c.CancellationToken) is IInvocationOperation action &&
                                action.Arguments.Any(a => ReadsField(a.Value)))
                                Report(MutableTarget, lambda);
                        }
                    }
                    return;
                }

                if (c.ContainingSymbol is not IMethodSymbol method || !IsWidget(method.ContainingType, widget)) return;
                if (method is { Name: "Render", IsOverride: true } && !InNestedFunction(call))
                {
                    if (Is(widget) && target.Name is "CreateModel" or "CreateResource" or
                        "CreateQueryResource" or "CreateCursorResource" or "CreatePagedResource" &&
                        !call.Syntax.Ancestors().OfType<AssignmentExpressionSyntax>().Any(a => a.IsKind(SyntaxKind.CoalesceAssignmentExpression)))
                        Report(RenderOwner, call.Syntax);
                    if (target.Name == "Run" && target.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task" &&
                        Discarded(call) is not null)
                        Report(RenderWork, call.Syntax);
                }

                // Only flag a concrete busy=true immediately before a discarded operation.
                if (target.ReturnType.Name == "WidgetOperationHandle" &&
                    target.ReturnType.ToDisplayString() == "WidgetRail.WidgetSdk.WidgetOperationHandle" &&
                    Discarded(call) is { Parent: IBlockOperation body } statement &&
                    body.Operations.IndexOf(statement) is var index && index > 0 &&
                    body.Operations[index - 1] is IExpressionStatementOperation
                    { Operation: ISimpleAssignmentOperation { Value.ConstantValue.Value: true } set } &&
                    (set.Target is IFieldReferenceOperation field && IsBusy(field.Field.Name) ||
                     set.Target is IPropertyReferenceOperation property && IsBusy(property.Property.Name)))
                    Report(Admission, call.Syntax);
            }, OperationKind.Invocation);
        });
    }

    private static bool IsBusy(string name) => name.TrimStart('_').ToLowerInvariant() is "busy" or "isbusy" or "loading" or "isloading";

    private static IExpressionStatementOperation? Discarded(IInvocationOperation call) =>
        (call.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation } discard
            ? discard.Parent : call.Parent) as IExpressionStatementOperation;

    private static bool ReadsField(IOperation value)
    {
        while (true)
        {
            if (value is IConversionOperation conversion) value = conversion.Operand;
            else if (value is IPropertyReferenceOperation { Instance: { } instance }) value = instance;
            else return value is IFieldReferenceOperation { Field: { IsConst: false, IsReadOnly: false } };
        }
    }

    private static bool InNestedFunction(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
            if (parent is IAnonymousFunctionOperation or ILocalFunctionOperation) return true;
        return false;
    }

    private static bool IsWidget(INamedTypeSymbol? type, INamedTypeSymbol widget)
    {
        for (; type is not null; type = type.BaseType)
            if (SymbolEqualityComparer.Default.Equals(type, widget)) return true;
        return false;
    }
}
