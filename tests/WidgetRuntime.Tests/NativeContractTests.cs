using System.Reflection;
using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class NativeContractTests
{
    internal static Task Coverage()
    {
        // Check the generated context directly even on a managed test runner.
        // A new SDK operation must not wait until a user invokes it to fail.
        var operations = typeof(Widget).Assembly.ExportedTypes
            .SelectMany(type => type.GetProperties(BindingFlags.Static | BindingFlags.Public)
                .Select(property => property.PropertyType)
                .Concat(type.GetMethods(BindingFlags.Static | BindingFlags.Public)
                    .Where(method => !method.ContainsGenericParameters && !method.IsSpecialName)
                    .Select(method => method.ReturnType))
                .Concat(type.GetFields(BindingFlags.Static | BindingFlags.Public).Select(field => field.FieldType)))
            .Where(type => type.IsGenericType &&
                (type.GetGenericTypeDefinition() == typeof(WidgetCapabilityOperation<,>) ||
                 type.GetGenericTypeDefinition() == typeof(WidgetCapabilityEvent<>)))
            .SelectMany(type => type.GenericTypeArguments)
            // Controller Mapper constructs these operations inline in the widget.
            .Concat(new[] { typeof(ControllerMappingCommand), typeof(ControllerMappingSnapshot),
                typeof(ControllerMappingAssignment), typeof(ControllerMappingMode),
                typeof(ControllerButtonPrompt), typeof(ControllerButtonChoice) })
            .Distinct().ToArray();
        if (operations.Length < 100) throw new Exception("Incomplete capability inventory.");
        var missing = operations.Concat(typeof(RuntimeJson).Assembly.GetTypes()
                .Where(t => t.Namespace == typeof(RuntimeJson).Namespace && t.Name.EndsWith("Payload", StringComparison.Ordinal)))
            .Where(t => WorkerJsonContext.Default.GetTypeInfo(t) is null)
            .Concat(typeof(BrokerPipeClient).Assembly.GetTypes().Where(t =>
                t.Namespace == typeof(BrokerPipeClient).Namespace && t.Name.StartsWith("BrokerPipe", StringComparison.Ordinal)
                && t.GetMethod("<Clone>$") != null && t != typeof(BrokerPipeTransportOptions)
                && BrokerTransportJsonContext.Default.GetTypeInfo(t) is null)).ToList();
        if (missing.Count != 0) throw new Exception("Missing generated contracts: " + string.Join(", ", missing.Select(t => t.Name)));
        return Task.CompletedTask;
    }

    internal static Task Isolation()
    {
        var executable = Environment.ProcessPath!;
        foreach (var policy in Enum.GetValues<WidgetWorkerIsolationPolicy>())
        {
            try
            {
                new WidgetProcessOptions
                {
                    WidgetInstanceId = "native.test", ExecutablePath = executable,
                    NativePackageWorker = true, IsolationPolicy = policy,
                    IsolationKey = policy == WidgetWorkerIsolationPolicy.RequireAppContainer ? "test" : null
                }.Validate();
                throw new Exception("Native launch admitted without a verified package.");
            }
            catch (ArgumentException) { }
        }
        return Task.CompletedTask;
    }
}
