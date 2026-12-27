using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetRuntime;

internal static class WidgetRuntimeProtocol
{
    public const int CurrentVersion = 2;
    public const int DefaultMaximumMessageBytes = ProtocolConstants.MaximumEncodedArtworkFrameBytes;
    public const int AbsoluteMaximumMessageBytes = ProtocolConstants.MaximumEncodedArtworkFrameBytes;
    internal const int MaximumWorkerDiagnosticMessageLength = 512;
    internal const int MaximumProtocolValidationDiagnosticMessageLength = 640;
}

internal static class MessageTypes
{
    public const string Hello = "hello";
    public const string HelloAccepted = "hello-accepted";
    public const string Render = "render";
    public const string PreviewAction = "scenario-preview-action";
    public const string AcquireIndexedRange = "acquire-indexed-range";
    public const string IndexedLease = "indexed-lease";
    public const string ReleaseIndexedRange = "release-indexed-range";
    public const string IndexedInput = "indexed-input";
    public const string ResolveIndexedArtwork = "resolve-indexed-artwork";
    public const string CancelIndexedArtwork = "cancel-indexed-artwork";
    public const string ReadIndexedRange = "read-indexed-range";
    public const string IndexedRange = "indexed-range";
    public const string CancelIndexedRange = "cancel-indexed-range";
    public const string SetWidgetLifecycle = "set-widget-lifecycle";
    public const string Snapshot = "snapshot";
    public const string PresentationUpdate = "presentation-update";
    public const string Action = "action";
    public const string PinnedAction = "pinned-action-v1";
    public const string InlinePreviewAction = "inline-preview-action-v1";
    public const string ControllerInput = "controller-input";
    public const string PlayerCommand = "player-command";
    public const string PlayerResult = "player-result";
    public const string ControllerInputResult = "controller-input-result";
    // Separate request keeps the strict runtime-v2 handshake and existing
    // input payloads compatible with packaged application workers.
    public const string RevalidatedControllerInput = "revalidated-controller-input";
    public const string RevalidatedControllerInputResult = "revalidated-controller-input-result";
    public const string EmbeddedMediaPlaybackEvent = "embedded-media-playback-event";
    public const string NativePlayback = "native-playback";
    public const string IntentControl = "intent-control-v1";
    public const string DeliverIntent = "deliver-intent-v1";
    public const string CancelIntent = "cancel-intent-v1";
    public const string IntentResult = "intent-result-v1";
    public const string CancelTextSuggestions = "cancel-text-suggestions";
    public const string SuggestText = "suggest-text";
    public const string TextSuggestions = "text-suggestions";
    public const string ResolveArtwork = "resolve-artwork";
    public const string Artwork = "artwork";
    public const string DashboardGestureActivationRequested = "dashboard-gesture-activation-requested";
    public const string DashboardGestureActivationResult = "dashboard-gesture-activation-result";
    public const string Acknowledged = "acknowledged";
    public const string Invalidated = "invalidated";
    public const string TrayWorkTerminal = "tray-work-terminal";
    public const string ActionTerminal = "action-terminal";
    public const string ControllerActionFailed = "controller-action-failed";
    public const string Error = "error";
    public const string Stop = "stop";
}

internal static class WorkerErrorCodes
{
    internal const string RequestFailed = "worker_request_failed";
    internal const string ProtocolValidationFailed = "worker_protocol_validation_failed";
}

internal sealed record RuntimeEnvelope
{
    public int ProtocolVersion { get; init; } = WidgetRuntimeProtocol.CurrentVersion;
    public required string Type { get; init; }
    public long RequestId { get; init; }
    public required JsonElement Payload { get; init; }
}

internal sealed record HelloPayload(string WidgetInstanceId, string SessionNonce);
internal sealed record HelloAcceptedPayload(bool SupportsActionTerminals = false);
internal sealed record WidgetLifecyclePayload(WidgetLifecycleState State);
internal sealed record RenderPayload
{
    public string? PrepareTrayAction { get; init; }
    public PresentationUpdateCapabilities? UpdateCapabilities { get; init; }
    public long BaseSequence { get; init; }
    public string? PresentationGeneration { get; init; }
    public bool RequireCheckpoint { get; init; } = true;
}
internal sealed record RuntimeRenderRequest(
    WidgetPresentationTransactionKind TransactionKind,
    long BaseSequence,
    long RecoveryOriginSequence,
    string? PresentationGeneration,
    PresentationUpdateCapabilities UpdateCapabilities);
internal sealed record WidgetRuntimePresentation(
    WidgetPresentationTransactionKind TransactionKind,
    long RequestBaseSequence,
    long RecoveryOriginSequence,
    WidgetRail.WidgetProtocol.ViewSnapshot Snapshot,
    WidgetRail.WidgetProtocol.PresentationUpdateBatch? Update);
internal sealed record InvalidationPayload(long Revision);
internal sealed record ActionAdmissionPayload(WidgetOperationAdmission Admission);
internal sealed record ActionTerminalPayload(
    long ExecutionId,
    WidgetActionExecutionOutcome Outcome);
internal sealed record ControllerActionFailurePayload(
    string ActionId,
    string SourceElementId,
    string Message);
internal sealed record ErrorPayload(string Code, string Message);
internal sealed record PlayerDispatch(WidgetRail.WidgetProtocol.WidgetPlayerRequest Request, long ExpiresAt);
internal sealed record ControllerInputResultPayload(bool Handled)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WorkPending { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }
}
internal sealed record TrayWorkTerminalPayload(long Sequence, [property: JsonRequired] TrayActionResult Result);
internal sealed record IntentDeliveryPayload(long DeliveryId, WidgetIntentRequest Intent, bool Control = false, WidgetIntentFeedback? Feedback = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Prepare = false);
internal sealed record IntentCancellationPayload(long DeliveryId);
internal sealed record IntentDeliveryResultPayload([property: JsonRequired] WidgetIntentResult Result, bool ControlResult = false, WidgetIntentRequest? PreparedIntent = null);
// Null means rejected before invoking any widget handler, never unhandled.
internal sealed record RevalidatedControllerInputPayload(ControllerInputEvent Input, string? ActionId);
internal sealed record RevalidatedControllerInputResultPayload(bool? Handled);
internal sealed record ReleaseIndexedRangePayload(string LeaseId);
internal sealed record IndexedReleaseResultPayload([property: JsonRequired] bool Released);
internal sealed record IndexedCancellationResultPayload([property: JsonRequired] bool Cancelled);
internal sealed record IndexedInputPayload(IndexedCollectionInputRequest Input, IndexedCollectionInputContext Correlation);
internal sealed record IndexedInputAdmissionPayload(WidgetOperationAdmission? Admission);
internal sealed record ResolveIndexedArtworkPayload(IndexedCollectionItemReference Item, string ArtworkHandle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AllowFileSource = false);
internal sealed record CancelIndexedArtworkPayload(long RequestId);
internal sealed record ResolveArtworkPayload(string ArtworkHandle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AllowFileSource = false);
internal sealed record EncodedArtworkPayload(string? ContentType, string? ContentBase64,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ArtworkFileReference? File = null);
internal sealed record DashboardGestureActivationRequestPayload(
    long ActivationId,
    string CapabilityId,
    string OperationId,
    long InputSequence,
    long SnapshotSequence);
internal sealed record DashboardGestureActivationResultPayload(
    long ActivationId,
    bool Authorized);

internal sealed record PreviewActionStep(int ElapsedMs, string Event);
internal sealed record PreviewActionTrace(bool Bound, bool Handled, int Before, int After, PreviewActionStep[] Steps);
internal sealed record EmptyReply;

internal static class RuntimeJson
{
    internal static System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> TypeInfo<T>() =>
        (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T));
    internal static readonly JsonSerializerOptions Options = CreateOptions();

    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, TypeInfo<T>());

    public static T FromElement<T>(JsonElement value) =>
        value.Deserialize(TypeInfo<T>()) ?? throw new JsonException($"A {typeof(T).Name} payload was null.");

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        if (JsonSerializer.IsReflectionEnabledByDefault)
        {
            options.TypeInfoResolver = JsonSerializerOptions.Default.TypeInfoResolver;
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        }
        else
        {
            options.TypeInfoResolver = WorkerJsonContext.Default;
            ProtocolEnumConverters.Add(options, allowIntegers: true);
            WorkerEnumConverters.Add(options, allowIntegers: true);
        }
        options.MakeReadOnly();
        return options;
    }
}

internal sealed class LengthPrefixedJsonChannel(Stream stream, int maximumMessageBytes)
{
    private static readonly byte[] ArtworkSuffix = "\"}}"u8.ToArray();
    private readonly Stream _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    private readonly int _maximumMessageBytes = ValidateMaximum(maximumMessageBytes);
    private bool _writeFaulted;

    public async ValueTask WriteAsync(RuntimeEnvelope message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ThrowIfWriteFaulted();
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, RuntimeJson.TypeInfo<RuntimeEnvelope>());
        if (payload.Length == 0 || payload.Length > _maximumMessageBytes)
            throw new WidgetProtocolViolationException($"Message length {payload.Length} is outside the permitted range.");

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        try
        {
            await _stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _writeFaulted = true;
            throw;
        }
    }

    internal async ValueTask WriteArtworkAsync(
        long requestId,
        string contentType,
        ReadOnlyMemory<byte> artworkBytes,
        CancellationToken cancellationToken)
    {
        ThrowIfWriteFaulted();
        if (requestId < 0) throw new ArgumentOutOfRangeException(nameof(requestId));
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        if (artworkBytes.IsEmpty) throw new ArgumentException(
            "Artwork bytes cannot be empty.", nameof(artworkBytes));

        var contentTypeJson = JsonSerializer.Serialize(contentType, RuntimeJson.TypeInfo<string>());
        var prefix = Encoding.UTF8.GetBytes(
            "{\"protocolVersion\":" + WidgetRuntimeProtocol.CurrentVersion
            .ToString(CultureInfo.InvariantCulture) +
            ",\"type\":\"artwork\",\"requestId\":" +
            requestId.ToString(CultureInfo.InvariantCulture) +
            ",\"payload\":{\"contentType\":" + contentTypeJson +
            ",\"contentBase64\":\"");
        var encodedLength = checked(((long)artworkBytes.Length + 2L) / 3L * 4L);
        var frameLength = checked((long)prefix.Length + encodedLength + ArtworkSuffix.Length);
        if (frameLength <= 0 || frameLength > _maximumMessageBytes)
            throw new WidgetProtocolViolationException(
                $"Message length {frameLength} is outside the permitted range.");

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, (int)frameLength);
        var encoded = new byte[16 * 1024];
        try
        {
            await _stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            var offset = 0;
            while (offset < artworkBytes.Length)
            {
                var remaining = artworkBytes.Length - offset;
                var count = Math.Min(12 * 1024, remaining);
                if (count < remaining) count -= count % 3;
                var final = count == remaining;
                var written = EncodeBase64(
                    artworkBytes.Slice(offset, count), encoded, final);
                await _stream.WriteAsync(
                    encoded.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
                offset += count;
            }
            await _stream.WriteAsync(ArtworkSuffix, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _writeFaulted = true;
            throw;
        }
    }

    public async ValueTask<RuntimeEnvelope> ReadAsync(CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await _stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > _maximumMessageBytes)
            throw new WidgetProtocolViolationException($"Peer announced invalid message length {length}.");

        var payload = new byte[length];
        await _stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        var envelope = JsonSerializer.Deserialize(payload, RuntimeJson.TypeInfo<RuntimeEnvelope>())
            ?? throw new WidgetProtocolViolationException("Peer sent a null message.");
        if (envelope.ProtocolVersion != WidgetRuntimeProtocol.CurrentVersion)
            throw new WidgetProtocolViolationException(
                $"Unsupported runtime protocol {envelope.ProtocolVersion}; expected {WidgetRuntimeProtocol.CurrentVersion}.");
        if (string.IsNullOrWhiteSpace(envelope.Type) || envelope.Type.Length > 64)
            throw new WidgetProtocolViolationException("Message type is missing or too long.");
        if (envelope.RequestId < 0)
            throw new WidgetProtocolViolationException("Request ID cannot be negative.");
        return envelope;
    }

    private static int ValidateMaximum(int value)
    {
        if (value is < 256 or > WidgetRuntimeProtocol.AbsoluteMaximumMessageBytes)
            throw new ArgumentOutOfRangeException(nameof(value));
        return value;
    }

    private static int EncodeBase64(
        ReadOnlyMemory<byte> source,
        byte[] destination,
        bool isFinalBlock)
    {
        var status = Base64.EncodeToUtf8(
            source.Span, destination, out var consumed, out var written,
            isFinalBlock);
        if (status != OperationStatus.Done || consumed != source.Length)
            throw new InvalidOperationException("Artwork Base64 encoding did not complete.");
        return written;
    }

    private void ThrowIfWriteFaulted()
    {
        if (_writeFaulted)
            throw new InvalidOperationException(
                "The runtime channel cannot be reused after a partial write.");
    }
}

internal sealed class WidgetProtocolViolationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
