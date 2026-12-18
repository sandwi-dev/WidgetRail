using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.PlatformBroker;

// Worker wire types must remain available when reflection is disabled.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(BrokerLifecycleState))]
[JsonSerializable(typeof(BrokerPipeCancel))]
[JsonSerializable(typeof(BrokerPipeEnvelope))]
[JsonSerializable(typeof(BrokerPipeError))]
[JsonSerializable(typeof(BrokerPipeEvent))]
[JsonSerializable(typeof(BrokerPipeHello))]
[JsonSerializable(typeof(BrokerPipeLifecycle))]
[JsonSerializable(typeof(BrokerPipeSubscriptionRequest))]
[JsonSerializable(typeof(BrokerPipeUnsubscribe))]
[JsonSerializable(typeof(BrokerPipeSubscriptionRevoked))]
[JsonSerializable(typeof(BrokerRequestEnvelope))]
[JsonSerializable(typeof(BrokerResponseEnvelope))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class BrokerTransportJsonContext : JsonSerializerContext;
