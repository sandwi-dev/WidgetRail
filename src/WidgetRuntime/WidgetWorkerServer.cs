using System.IO.Pipes;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetRuntime;

internal sealed class WidgetWorkerServer
{
    private readonly Widget _widget;
    private readonly string _widgetInstanceId;
    private readonly string _pipeName;
    private readonly string _sessionNonce;
    private readonly int _maximumMessageBytes;
    private readonly WidgetWorkerDiagnosticLog? _diagnostics;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<bool>>
        _dashboardGestureActivations = new();
    private LengthPrefixedJsonChannel? _channel;
    private WidgetWorkerNotificationLane? _notificationLane;
    private Task nativePlaybackReply = Task.CompletedTask;
    private CancellationToken _runCancellation;
    private long _sequence;
    private long _dashboardGestureActivationId;
    private bool _actionTerminalsEnabled;
    internal bool IsScenarioPreview { get; init; }

    public WidgetWorkerServer(
        Widget widget,
        string widgetInstanceId,
        string pipeName,
        int maximumMessageBytes = WidgetRuntimeProtocol.DefaultMaximumMessageBytes,
        IWidgetCapabilityClient? capabilityClient = null,
        string sessionNonce = "",
        WidgetWorkerDiagnosticLog? diagnostics = null)
        : this(
            widget,
            widgetInstanceId,
            pipeName,
            maximumMessageBytes,
            new WidgetHostServices(
                capabilityClient ?? UnavailableWidgetCapabilityClient.Instance),
            sessionNonce,
            diagnostics)
    {
    }

    internal WidgetWorkerServer(
        Widget widget,
        string widgetInstanceId,
        string pipeName,
        int maximumMessageBytes,
        WidgetHostServices hostServices,
        string sessionNonce,
        WidgetWorkerDiagnosticLog? diagnostics = null)
    {
        _widget = widget ?? throw new ArgumentNullException(nameof(widget));
        _widgetInstanceId = ValidateIdentifier(widgetInstanceId);
        _pipeName = ValidatePipeName(pipeName);
        _sessionNonce = ValidateSessionNonce(sessionNonce);
        _maximumMessageBytes = maximumMessageBytes is >= 256 and <= WidgetRuntimeProtocol.AbsoluteMaximumMessageBytes
            ? maximumMessageBytes
            : throw new ArgumentOutOfRangeException(nameof(maximumMessageBytes));
        _diagnostics = diagnostics;
        _widget.AttachHostServices(hostServices ?? throw new ArgumentNullException(nameof(hostServices)));
        if (hostServices.Capabilities is IDashboardGestureActivatingCapabilityClient activatingClient)
            activatingClient.SetDashboardGestureActivator(ActivateDashboardGestureAuthorityAsync);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        WidgetWorkerNotificationLane? notifications = null;
        WidgetIndexedRangeLane? indexedRanges = null;
        WidgetTextSuggestionLane? textSuggestions = null;
        WidgetIndexedArtworkLane? indexedArtwork = null;
        WidgetIntentLane? intents = null;
        await using var pipe = new NamedPipeClientStream(
            ".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
        _channel = new LengthPrefixedJsonChannel(pipe, _maximumMessageBytes);
        _runCancellation = cancellationToken;

        await SendAsync(new RuntimeEnvelope
        {
            Type = MessageTypes.Hello,
            Payload = RuntimeJson.ToElement(new HelloPayload(_widgetInstanceId, _sessionNonce)),
        }, cancellationToken).ConfigureAwait(false);
        var acceptance = await _channel.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (acceptance.Type != MessageTypes.HelloAccepted || acceptance.RequestId != 0)
            throw new WidgetProtocolViolationException("Host did not accept the worker handshake.");
        _actionTerminalsEnabled = RuntimeJson.FromElement<HelloAcceptedPayload>(
            acceptance.Payload).SupportsActionTerminals;

        notifications = new WidgetWorkerNotificationLane(SendAsync, cancellationToken);
        _notificationLane = notifications;
        _widget.Invalidated += OnInvalidated;
        _widget.ActionFailed += OnActionFailed;
        _widget.ActionTerminated += OnActionTerminated;
        try
        {
            await _widget.InitializeAsync(cancellationToken).ConfigureAwait(false);
            using var requestLoopCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var requests = Channel.CreateBounded<RuntimeEnvelope>(new BoundedChannelOptions(
                Widget.ActionQueueCapacity + 1)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
                AllowSynchronousContinuations = false,
            });
            Exception? readerFailure = null;
            void ReadLaneFailed(Exception exception)
            {
                Interlocked.CompareExchange(ref readerFailure, exception, null);
                requestLoopCancellation.Cancel();
            }
            indexedRanges = new(_widget, SendAsync, ReadLaneFailed, requestLoopCancellation.Token);
            textSuggestions = new(_widget, SendAsync, ReadLaneFailed, requestLoopCancellation.Token);
            indexedArtwork = new(_widget, SendEncodedArtworkAsync, SendAsync, ReadLaneFailed, requestLoopCancellation.Token);
            intents = new(_widget, SendAsync, ReadLaneFailed, requestLoopCancellation.Token);
            var pendingRequests = 0;
            var stopQueued = false;
            var processor = ProcessRequestsAsync(
                requests.Reader, requestLoopCancellation);
            try
            {
                while (!requestLoopCancellation.IsCancellationRequested)
                {
                    var request = await ReadRequestAsync(
                            _channel, notifications, requestLoopCancellation.Token)
                        .ConfigureAwait(false);
                    if (request.RequestId == 0 &&
                        request.Type == MessageTypes.DashboardGestureActivationResult)
                    {
                        CompleteDashboardGestureActivation(request.Payload);
                        continue;
                    }
                    if (request.RequestId == 0)
                        throw new WidgetProtocolViolationException(
                            "Host requests require a non-zero request ID.");

                    if (request.Type == MessageTypes.Stop)
                    {
                        if (stopQueued)
                        {
                            await ReplyAsync(MessageTypes.Error, request.RequestId,
                                    new ErrorPayload("worker_stopping", "Worker shutdown is already queued."),
                                    requestLoopCancellation.Token)
                                .ConfigureAwait(false);
                            continue;
                        }
                        stopQueued = true;
                        if (!requests.Writer.TryWrite(request))
                            throw new WidgetProtocolViolationException(
                                "The bounded worker request queue rejected its reserved stop slot.");
                        continue;
                    }

                    if (stopQueued)
                    {
                        await ReplyAsync(MessageTypes.Error, request.RequestId,
                                new ErrorPayload("worker_stopping", "Worker shutdown is already queued."),
                                requestLoopCancellation.Token)
                            .ConfigureAwait(false);
                        continue;
                    }

                    if (request.Type == MessageTypes.CancelTextSuggestions)
                    {
                        var cancel = RuntimeJson.FromElement<TextSuggestionQuery>(request.Payload);
                        await ReplyAsync(MessageTypes.Acknowledged, request.RequestId, new IndexedCancellationResultPayload(textSuggestions.Cancel(cancel)), requestLoopCancellation.Token).ConfigureAwait(false);
                        continue;
                    }
                    if (request.Type == MessageTypes.SuggestText)
                    {
                        try
                        {
                            if (!textSuggestions.TryRead(request.RequestId, RuntimeJson.FromElement<TextSuggestionQuery>(request.Payload)))
                                await ReplyAsync(MessageTypes.TextSuggestions, request.RequestId, TextSuggestionResult.NotAvailable, requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        catch (Exception error) when (error is ArgumentException or JsonException)
                        {
                            await ReplyAsync(MessageTypes.TextSuggestions, request.RequestId, TextSuggestionResult.NotAvailable, requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (request.Type is MessageTypes.DeliverIntent or MessageTypes.IntentControl or MessageTypes.CancelIntent)
                    {
                        try
                        {
                            if (request.Type == MessageTypes.CancelIntent)
                            {
                                var cancel = RuntimeJson.FromElement<IntentCancellationPayload>(request.Payload);
                                var cancelled = await intents.CancelAsync(cancel.DeliveryId).ConfigureAwait(false);
                                await ReplyAsync(MessageTypes.Acknowledged, request.RequestId,
                                    new IndexedCancellationResultPayload(cancelled), requestLoopCancellation.Token).ConfigureAwait(false);
                            }
                            else if (!intents.TryDeliver(request.RequestId, RuntimeJson.FromElement<IntentDeliveryPayload>(request.Payload)))
                                await ReplyAsync(MessageTypes.IntentResult, request.RequestId,
                                    new IntentDeliveryResultPayload(WidgetIntentResult.Rejected), requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        catch (Exception error) when (error is ArgumentException or JsonException)
                        {
                            await SendAsync(WidgetIndexedRangeLane.Error(request.RequestId, "intent_invalid", "Invalid intent delivery."),
                                requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (request.Type is MessageTypes.ReadIndexedRange or MessageTypes.AcquireIndexedRange or MessageTypes.CancelIndexedRange)
                    {
                        try
                        {
                            var rangeRequest = RuntimeJson.FromElement<IndexedCollectionRangeRequest>(request.Payload);
                            if (request.Type == MessageTypes.CancelIndexedRange)
                            {
                                var cancelled = indexedRanges.Cancel(rangeRequest);
                                await ReplyAsync(MessageTypes.Acknowledged, request.RequestId, new IndexedCancellationResultPayload(cancelled), requestLoopCancellation.Token).ConfigureAwait(false);
                            }
                            else if (!indexedRanges.TryRead(request.RequestId, rangeRequest, out var code, request.Type == MessageTypes.AcquireIndexedRange))
                                await SendAsync(WidgetIndexedRangeLane.Error(request.RequestId, code, "The indexed range demand was not admitted."), requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is ArgumentException or JsonException or ProtocolValidationException)
                        {
                            await SendAsync(WidgetIndexedRangeLane.Error(request.RequestId, "indexed_range_invalid", "The indexed range request is invalid."), requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (request.Type is MessageTypes.ResolveIndexedArtwork or MessageTypes.CancelIndexedArtwork)
                    {
                        try
                        {
                            if (request.Type == MessageTypes.CancelIndexedArtwork)
                            {
                                var cancel = RuntimeJson.FromElement<CancelIndexedArtworkPayload>(request.Payload);
                                await ReplyAsync(MessageTypes.Acknowledged, request.RequestId,
                                    new IndexedCancellationResultPayload(indexedArtwork.Cancel(cancel.RequestId)), requestLoopCancellation.Token).ConfigureAwait(false);
                            }
                            else
                            {
                                var artwork = RuntimeJson.FromElement<ResolveIndexedArtworkPayload>(request.Payload);
                                if (!indexedArtwork.TryRead(request.RequestId, artwork, out var code))
                                    await SendAsync(WidgetIndexedRangeLane.Error(request.RequestId, code, "The indexed artwork request was not admitted."), requestLoopCancellation.Token).ConfigureAwait(false);
                            }
                        }
                        catch (Exception error) when (error is ArgumentException or JsonException)
                        {
                            await SendAsync(WidgetIndexedRangeLane.Error(request.RequestId, "indexed_artwork_invalid", "The indexed artwork request is invalid."), requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (request.Type == MessageTypes.ReleaseIndexedRange)
                    {
                        try
                        {
                            var release = RuntimeJson.FromElement<ReleaseIndexedRangePayload>(request.Payload);
                            if (!Guid.TryParseExact(release.LeaseId, "N", out _)) throw new ArgumentException("Invalid indexed lease identity.");
                            await ReplyAsync(MessageTypes.Acknowledged, request.RequestId,
                                new IndexedReleaseResultPayload(_widget.ReleaseIndexedRange(release.LeaseId)), requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        catch (Exception error) when (error is ArgumentException or JsonException)
                        {
                            await SendAsync(WidgetIndexedRangeLane.Error(request.RequestId, "indexed_lease_invalid", "The indexed lease reference is invalid."), requestLoopCancellation.Token).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (Interlocked.Increment(ref pendingRequests) >
                        Widget.ActionQueueCapacity)
                    {
                        Interlocked.Decrement(ref pendingRequests);
                        await ReplyAsync(MessageTypes.Error, request.RequestId,
                                new ErrorPayload("worker_busy", "The worker request queue is full."),
                                requestLoopCancellation.Token)
                            .ConfigureAwait(false);
                        continue;
                    }
                    if (!requests.Writer.TryWrite(request))
                    {
                        Interlocked.Decrement(ref pendingRequests);
                        throw new WidgetProtocolViolationException(
                            "The bounded worker request queue rejected an admitted request.");
                    }
                }
            }
            catch (OperationCanceledException) when (requestLoopCancellation.IsCancellationRequested)
            {
                // Graceful Stop and caller cancellation both wake the sole pipe reader.
            }
            catch (Exception exception)
            {
                readerFailure = exception;
                requestLoopCancellation.Cancel();
            }
            finally
            {
                requests.Writer.TryComplete(readerFailure);
            }

            try
            {
                await processor.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (readerFailure is not null)
            {
                // Preserve the protocol or transport failure that stopped the reader.
            }
            if (readerFailure is not null)
                throw readerFailure;

            async Task ProcessRequestsAsync(
                ChannelReader<RuntimeEnvelope> reader,
                CancellationTokenSource loopCancellation)
            {
                try
                {
                    await foreach (var request in reader.ReadAllAsync(loopCancellation.Token)
                                       .ConfigureAwait(false))
                    {
                        if (request.Type == MessageTypes.Stop)
                        {
                            await Task.WhenAll(indexedRanges.CloseAsync(), indexedArtwork.CloseAsync(), intents.CloseAsync(), textSuggestions.CloseAsync()).ConfigureAwait(false);
                            await ReplyAsync(
                                    MessageTypes.Acknowledged, request.RequestId, new EmptyReply(),
                                    loopCancellation.Token)
                                .ConfigureAwait(false);
                            return;
                        }

                        try
                        {
                            await HandleRequestAsync(request, loopCancellation.Token)
                                .ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            _diagnostics?.RecordRequestFailure(
                                request.RequestId, request.Type, exception);
                            await ReplyAsync(MessageTypes.Error, request.RequestId,
                                    new ErrorPayload(
                                        ErrorCode(exception), SafeMessage(exception)),
                                    loopCancellation.Token)
                                .ConfigureAwait(false);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref pendingRequests);
                        }
                    }
                }
                finally
                {
                    loopCancellation.Cancel();
                }
            }
        }
        finally
        {
            Exception? indexedDrainFailure = null;
            try
            {
                await Task.WhenAll(indexedRanges?.CloseAsync() ?? Task.CompletedTask, indexedArtwork?.CloseAsync() ?? Task.CompletedTask,
                    intents?.CloseAsync() ?? Task.CompletedTask, textSuggestions?.CloseAsync() ?? Task.CompletedTask).ConfigureAwait(false);
            }
            catch (Exception exception) { indexedDrainFailure = exception; }
            try
            {
                using var shutdownTimeout =
                    new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await nativePlaybackReply.WaitAsync(shutdownTimeout.Token).ConfigureAwait(false);
                    await _widget.DestroyAsync(shutdownTimeout.Token).AsTask()
                        .WaitAsync(shutdownTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (shutdownTimeout.IsCancellationRequested)
                {
                    // Destruction is bounded so a faulty widget cannot hang worker shutdown.
                }
                finally
                {
                    notifications?.Close();
                    try
                    {
                        if (notifications is not null)
                        {
                            try
                            {
                                await notifications.DrainAsync(TimeSpan.FromSeconds(2))
                                    .ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                // Caller cancellation is the existing worker terminal authority.
                            }
                        }
                    }
                    finally
                    {
                        _widget.Invalidated -= OnInvalidated;
                        _widget.ActionFailed -= OnActionFailed;
                        _widget.ActionTerminated -= OnActionTerminated;
                    }
                }
            }
            finally
            {
                foreach (var activation in _dashboardGestureActivations.Values)
                    activation.TrySetResult(false);
                _dashboardGestureActivations.Clear();
                _channel = null;
            }
            if (indexedDrainFailure is not null) throw indexedDrainFailure;
        }
    }

    private static async Task<RuntimeEnvelope> ReadRequestAsync(
        LengthPrefixedJsonChannel channel,
        WidgetWorkerNotificationLane notifications,
        CancellationToken cancellationToken)
    {
        using var readCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var read = channel.ReadAsync(readCancellation.Token).AsTask();
        var completed = await Task.WhenAny(read, notifications.Completion)
            .ConfigureAwait(false);
        if (completed == read)
            return await read.ConfigureAwait(false);

        readCancellation.Cancel();
        try
        {
            await read.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (readCancellation.IsCancellationRequested)
        {
            // The notification pump owns the terminal result selected below.
        }

        await notifications.Completion.ConfigureAwait(false);
        throw new IOException("The worker notification lane ended unexpectedly.");
    }

    private static string ValidateSessionNonce(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length != 64 || !value.All(char.IsAsciiHexDigit))
            throw new ArgumentException("The session nonce is invalid.", nameof(value));
        return value;
    }

    private async ValueTask<bool> ActivateDashboardGestureAuthorityAsync(
        WidgetCapabilityGestureContext gesture,
        string capabilityId,
        string operationId,
        CancellationToken cancellationToken)
    {
        if (!gesture.IsActive) return false;
        var activationId = Interlocked.Increment(ref _dashboardGestureActivationId);
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dashboardGestureActivations.TryAdd(activationId, completion))
            throw new WidgetProtocolViolationException(
                "Duplicate dashboard gesture activation ID.");
        try
        {
            await SendAsync(new RuntimeEnvelope
            {
                Type = MessageTypes.DashboardGestureActivationRequested,
                Payload = RuntimeJson.ToElement(new DashboardGestureActivationRequestPayload(
                    activationId,
                    capabilityId,
                    operationId,
                    gesture.InputSequence,
                    gesture.SnapshotSequence)),
            }, cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _runCancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            return await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            _dashboardGestureActivations.TryRemove(activationId, out _);
        }
    }

    private void CompleteDashboardGestureActivation(JsonElement payload)
    {
        var result = RuntimeJson.FromElement<DashboardGestureActivationResultPayload>(payload);
        if (result.ActivationId <= 0)
            throw new WidgetProtocolViolationException(
                "Dashboard gesture activation ID must be positive.");
        if (_dashboardGestureActivations.TryGetValue(result.ActivationId, out var completion))
            completion.TrySetResult(result.Authorized);
    }

    private async Task<PreviewActionTrace> TracePreviewAsync(ControllerInputEvent press, CancellationToken token)
    {
        bool? bound;
        try { bound = _widget.PreviewButton(press); }
        catch (WidgetTestInputException) { bound = null; }
        if (bound is null) return new(false, false, 0, 0, []);
        var before = _widget.PreviewOperationCount;
        var steps = new List<PreviewActionStep>(4);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _widget.PreviewActionTrace = (stage, code) =>
        {
            lock (steps)
                if (steps.Count < 32) steps.Add(new((int)clock.ElapsedMilliseconds, stage + "." + code));
        };
        try
        {
            var handled = await _widget.OnControllerInputAsync(press, token).ConfigureAwait(false);
            await WidgetTestHost.WaitForActionsAsync(_widget, token).ConfigureAwait(false);
            var after = _widget.PreviewOperationCount;
            lock (steps) return new(bound.Value, handled, before, after, steps.ToArray());
        }
        finally { _widget.PreviewActionTrace = null; }
    }

    private async Task HandleRequestAsync(RuntimeEnvelope request, CancellationToken cancellationToken)
    {
        switch (request.Type)
        {
        case MessageTypes.SetWidgetLifecycle:
            var lifecycle = RuntimeJson.FromElement<WidgetLifecyclePayload>(request.Payload);
            ValidateHostState(lifecycle.State);
            await _widget.SetLifecycleStateAsync(lifecycle.State, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(MessageTypes.Acknowledged, request.RequestId, new EmptyReply(), cancellationToken)
                .ConfigureAwait(false);
            break;
        case MessageTypes.PreviewAction when IsScenarioPreview:
            var press = RuntimeJson.FromElement<ControllerInputEvent>(request.Payload);
            ValidateControllerInput(press);
            var trace = await TracePreviewAsync(press, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(MessageTypes.PreviewAction, request.RequestId, trace, cancellationToken).ConfigureAwait(false);
            break;
        case MessageTypes.Render:
            var render = RuntimeJson.FromElement<RenderPayload>(request.Payload);
            var presentationRequest = ValidateRenderRequest(render);
            if (render.PrepareTrayAction is { } requestedAction)
            {
                if (!TrayActionContract.ValidId(requestedAction) || presentationRequest.TransactionKind != WidgetPresentationTransactionKind.OrdinaryCheckpoint)
                    throw new WidgetProtocolViolationException("Invalid tray preparation.");
                await _widget.PrepareTrayActionAsync(requestedAction, cancellationToken).ConfigureAwait(false);
            }
            var publication = _widget.RenderPublication(
                _widgetInstanceId,
                presentationRequest.TransactionKind ==
                    WidgetPresentationTransactionKind.IncrementalUpdate
                    ? presentationRequest.PresentationGeneration!
                    : new string('0', 32),
                NextPresentationSequence(
                    presentationRequest.RecoveryOriginSequence),
                presentationRequest.BaseSequence,
                presentationRequest.UpdateCapabilities,
                presentationRequest.TransactionKind,
                presentationRequest.RecoveryOriginSequence);
            var encoded = publication.EncodedPayload;
            if (encoded.IsEmpty)
                encoded = SnapshotJson.Serialize(publication.Snapshot);
            // SendAsync completes the entire write before returning. The
            // document owns the element throughout that await, including gate waits.
            using (var document = JsonDocument.Parse(encoded))
            {
                await SendAsync(new RuntimeEnvelope
                {
                    Type = publication.IsUpdate ? MessageTypes.PresentationUpdate : MessageTypes.Snapshot,
                    RequestId = request.RequestId,
                    Payload = document.RootElement,
                }, cancellationToken).ConfigureAwait(false);
            }
            break;
        case MessageTypes.IndexedInput:
            var indexedInput = RuntimeJson.FromElement<IndexedInputPayload>(request.Payload);
            IndexedCollectionInputContract.ValidateContext(indexedInput.Correlation);
            var indexedAdmission = _widget.AdmitIndexedInput(indexedInput.Input, indexedInput.Correlation);
            await ReplyAsync(MessageTypes.Acknowledged, request.RequestId,
                new IndexedInputAdmissionPayload(indexedAdmission), cancellationToken).ConfigureAwait(false);
            break;
        case MessageTypes.PinnedAction:
            var pinnedAction = RuntimeJson.FromElement<PinnedActionInput>(request.Payload);
            var pinnedAdmission = _widget.AdmitPinnedAction(pinnedAction);
            await ReplyAsync(MessageTypes.Acknowledged, request.RequestId,
                new PinnedActionResult(pinnedAdmission), cancellationToken).ConfigureAwait(false);
            break;
        case MessageTypes.InlinePreviewAction:
            var inlineAction = RuntimeJson.FromElement<InlinePreviewActionInput>(request.Payload);
            ValidateAction(inlineAction.Action);
            var inlineAdmission = _widget.AdmitInlinePreviewAction(inlineAction);
            await ReplyAsync(MessageTypes.Acknowledged, request.RequestId,
                new ActionAdmissionPayload(inlineAdmission), cancellationToken).ConfigureAwait(false);
            break;
        case MessageTypes.Action:
            var action = RuntimeJson.FromElement<WidgetActionEvent>(request.Payload);
            ValidateAction(action);
            var admission = _widget.AdmitAction(action);
            await ReplyAsync(
                    MessageTypes.Acknowledged,
                    request.RequestId,
                    new ActionAdmissionPayload(admission),
                    cancellationToken)
                .ConfigureAwait(false);
            break;
        case MessageTypes.ResolveArtwork:
            var artworkRequest = RuntimeJson.FromElement<ResolveArtworkPayload>(request.Payload);
            var artwork = await _widget.ResolveArtworkSourceAsync(
                artworkRequest.ArtworkHandle, artworkRequest.AllowFileSource, cancellationToken).ConfigureAwait(false);
            if (artwork is not null && !WidgetArtworkSourceContract.IsValid(artwork))
                throw new WidgetProtocolViolationException(
                    "Widget returned invalid trusted encoded artwork.");
            if (artwork is WidgetFileArtwork fileArtwork)
            {
                await ReplyAsync(MessageTypes.Artwork, request.RequestId,
                    new EncodedArtworkPayload(null, null, fileArtwork.File), cancellationToken).ConfigureAwait(false);
            }
            else if (artwork is null)
            {
                await ReplyAsync(
                    MessageTypes.Artwork,
                    request.RequestId,
                    new EncodedArtworkPayload(null, null),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await SendArtworkAsync(
                    request.RequestId,
                    WidgetEncodedArtworkContract.ContentTypeValue(((WidgetEncodedArtwork)artwork).ContentType),
                    ((WidgetEncodedArtwork)artwork).Bytes,
                    cancellationToken).ConfigureAwait(false);
            }
            break;
        case MessageTypes.RevalidatedControllerInput:
            var revalidatedRequest = RuntimeJson.FromElement<RevalidatedControllerInputPayload>(request.Payload);
            ValidateControllerInput(revalidatedRequest.Input);
            var revalidatedResult = await AdmitRevalidatedControllerInputAsync(
                _widget, revalidatedRequest.Input, cancellationToken, revalidatedRequest.ActionId).ConfigureAwait(false);
            await ReplyAsync(MessageTypes.RevalidatedControllerInputResult, request.RequestId,
                new RevalidatedControllerInputResultPayload(revalidatedResult), cancellationToken)
                .ConfigureAwait(false);
            break;
        case MessageTypes.ControllerInput:
            var input = RuntimeJson.FromElement<ControllerInputEvent>(request.Payload);
            ValidateControllerInput(input);
            if (input is { Context: ControllerInputContext.TrayQuickAction, TrackTrayWork: true })
            {
                var work = RunTrackedTrayActionAsync(input, cancellationToken);
                var pending = !work.IsCompleted;
                var immediate = pending ? TrayActionResult.Success : await work.ConfigureAwait(false);
                await ReplyAsync(MessageTypes.ControllerInputResult, request.RequestId,
                    new ControllerInputResultPayload(immediate.Handled) { WorkPending = pending, Reason = immediate.Reason }, cancellationToken).ConfigureAwait(false);
                if (pending) _ = ReportTrayCompletionAsync(input.Sequence, work, cancellationToken);
                break;
            }
            using (input is
                {
                    Context: ControllerInputContext.DashboardQuickAction or ControllerInputContext.TrayQuickAction,
                    Origin: ControllerInputOrigin.PhysicalController,
                } || input is { Context: ControllerInputContext.TrayQuickAction, TrayOffer: { CaptureCommand: not null } or { MediaCommand: not null } }
                ? WidgetCapabilityInvocationContext.Enter(
                    new WidgetCapabilityGestureContext(
                        input.Sequence, input.SnapshotSequence))
                : null)
            {
            var result = input.Context == ControllerInputContext.TrayQuickAction
                ? await _widget.DispatchTrayActionAsync(input, cancellationToken).ConfigureAwait(false)
                : new TrayActionResult(await _widget.OnControllerInputAsync(input, cancellationToken).ConfigureAwait(false));
            await ReplyAsync(MessageTypes.ControllerInputResult, request.RequestId,
                    new ControllerInputResultPayload(result.Handled) { Reason = result.Reason }, cancellationToken)
                .ConfigureAwait(false);
            }
            break;
        case MessageTypes.PlayerCommand:
        {
            var command = RuntimeJson.FromElement<PlayerDispatch>(request.Payload);
            var remaining = command.ExpiresAt - Environment.TickCount64;
            bool accepted = false;
            if (remaining is > 0 and <= 1500)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter((int)remaining);
                try { accepted = await _widget.DispatchPlayerCommandAsync(command.Request, deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                catch (WidgetCapabilityException) { }
                catch (WidgetCapabilityUnavailableException) { }
            }
            await ReplyAsync(MessageTypes.PlayerResult, request.RequestId, new ControllerInputResultPayload(accepted), cancellationToken)
                .ConfigureAwait(false);
            break;
        }
        case MessageTypes.NativePlayback:
            var playback = RuntimeJson.FromElement<NativePlaybackEvent>(request.Payload);
            if (!playback.IsWellFormed()) throw new WidgetProtocolViolationException("Invalid native playback event.");
            // A queue handoff can involve a network request. Keep the normal
            // worker loop available for Stop, Skip and presentation reads.
            if (!nativePlaybackReply.IsCompleted)
                throw new WidgetProtocolViolationException("Native playback observation already pending.");
            nativePlaybackReply = ReplyToPlaybackAsync(request.RequestId, playback, cancellationToken);
            break;
        case MessageTypes.EmbeddedMediaPlaybackEvent:
            var playbackEvent = RuntimeJson.FromElement<EmbeddedMediaPlaybackEvent>(request.Payload);
            await _widget.ApplyEmbeddedMediaPlaybackEventAsync(
                playbackEvent, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(
                MessageTypes.Acknowledged, request.RequestId, new EmptyReply(), cancellationToken)
                .ConfigureAwait(false);
            break;
        default:
            throw new WidgetProtocolViolationException($"Unknown request type '{request.Type}'.");
        }
    }

    internal static async ValueTask<bool?> AdmitRevalidatedControllerInputAsync(
        Widget widget, ControllerInputEvent input, CancellationToken cancellationToken,
        string? admittedActionId = null)
    {
        // The bridge proved origin/current declarative bindings compatible.
        // An explicit action binding keeps the existing declared-action contract.
        // Unbound private override semantics cannot be established by focus alone.
        // Check the actual virtual slot, including inherited overrides.
        Func<ControllerInputEvent, CancellationToken, ValueTask<bool>> handler = widget.OnControllerInputAsync;
        var hasOverride = handler.Method.DeclaringType != typeof(Widget);
        if (input.Context is not (ControllerInputContext.OpenWidget or
                ControllerInputContext.PinnedSurface) ||
            (hasOverride && string.IsNullOrWhiteSpace(admittedActionId)) ||
            !widget.HasControllerInputSnapshot(input.SnapshotSequence))
            return null;
        // Worker requests are serialized: a render cannot slip between this
        // check and the SDK's synchronous routing/admission. Invoke only once.
        return await widget.OnControllerInputAsync(input, cancellationToken).ConfigureAwait(false);
    }

    private async Task ReplyToPlaybackAsync(long id, NativePlaybackEvent playback, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await _widget.OnNativePlaybackAsync(playback, deadline.Token).ConfigureAwait(false);
            if (!token.IsCancellationRequested)
                await ReplyAsync(MessageTypes.Acknowledged, id, new EmptyReply(), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (token.IsCancellationRequested) return;
            try
            {
                await ReplyAsync(MessageTypes.Error, id, new ErrorPayload("native_playback_failed",
                    "Playback could not continue."), token).ConfigureAwait(false);
            }
            catch (Exception disconnected) when (disconnected is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
    }

    private void OnInvalidated(object? sender, WidgetInvalidatedEventArgs args)
    {
        _ = sender;
        _ = GetNotificationLane().EnqueueInvalidation(args.Revision);
    }

    private void OnActionFailed(object? sender, WidgetActionFailedEventArgs args)
    {
        _ = sender;
        _ = GetNotificationLane().EnqueueActionFailure(
            new ControllerActionFailurePayload(
                args.Action.ActionId,
                args.Action.SourceElementId,
                "Action failed."));
    }

    private async Task<TrayActionResult> RunTrackedTrayActionAsync(ControllerInputEvent input, CancellationToken token)
    {
        using var gesture = WidgetCapabilityInvocationContext.Enter(new WidgetCapabilityGestureContext(input.Sequence, input.SnapshotSequence));
        return await _widget!.DispatchTrayActionAsync(input, token).ConfigureAwait(false);
    }

    private async Task ReportTrayCompletionAsync(long sequence, Task<TrayActionResult> work, CancellationToken token)
    {
        TrayActionResult result;
        try { result = await work.ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            result = TrayActionResult.Unavailable("The widget could not finish this action.");
        }
        if (token.IsCancellationRequested) return;
        try
        {
            await SendAsync(new RuntimeEnvelope { Type = MessageTypes.TrayWorkTerminal,
                Payload = RuntimeJson.ToElement(new TrayWorkTerminalPayload(sequence, result)) }, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    private void OnActionTerminated(object? sender, WidgetActionExecutionTerminal terminal)
    {
        _ = sender;
        if (!_actionTerminalsEnabled) return;
        _ = GetNotificationLane().EnqueueActionTerminal(
            new ActionTerminalPayload(terminal.ExecutionId, terminal.Outcome));
    }

    private WidgetWorkerNotificationLane GetNotificationLane() =>
        _notificationLane ?? throw new InvalidOperationException(
            "Worker notification admission is not active.");

    private Task ReplyAsync<T>(string type, long requestId, T payload, CancellationToken cancellationToken) =>
        SendAsync(new RuntimeEnvelope
        {
            Type = type,
            RequestId = requestId,
            Payload = RuntimeJson.ToElement(payload),
        }, cancellationToken);

    private Task SendEncodedArtworkAsync(long requestId, WidgetArtworkSource? artwork, CancellationToken cancellationToken) =>
        artwork is WidgetFileArtwork file ? ReplyAsync(MessageTypes.Artwork, requestId, new EncodedArtworkPayload(null, null, file.File), cancellationToken) :
        artwork is null
            ? ReplyAsync(MessageTypes.Artwork, requestId, new EncodedArtworkPayload(null, null), cancellationToken)
            : SendArtworkAsync(requestId, WidgetEncodedArtworkContract.ContentTypeValue(((WidgetEncodedArtwork)artwork).ContentType), ((WidgetEncodedArtwork)artwork).Bytes, cancellationToken);

    private async Task SendArtworkAsync(
        long requestId,
        string contentType,
        ReadOnlyMemory<byte> artworkBytes,
        CancellationToken cancellationToken)
    {
        var channel = _channel ?? throw new InvalidOperationException("Worker is not connected.");
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await channel.WriteArtworkAsync(
                requestId, contentType, artworkBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task SendAsync(RuntimeEnvelope envelope, CancellationToken cancellationToken)
    {
        var channel = _channel ?? throw new InvalidOperationException("Worker is not connected.");
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await channel.WriteAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static void ValidateAction(WidgetActionEvent action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (string.IsNullOrWhiteSpace(action.ActionId) || action.ActionId.Length > 128)
            throw new WidgetProtocolViolationException("Action ID is missing or too long.");
        if (string.IsNullOrWhiteSpace(action.SourceElementId) || action.SourceElementId.Length > 128)
            throw new WidgetProtocolViolationException("Action source ID is missing or too long.");
        if (action.Sequence < 0 || action.MonotonicTimestampMicroseconds < 0)
            throw new WidgetProtocolViolationException("Action sequence and timestamp cannot be negative.");
        if (action.RequestedValue is { } requested && !double.IsFinite(requested))
            throw new WidgetProtocolViolationException("Requested action value must be finite.");
        if (action.InputScopeId is { } actionScope &&
            (actionScope.Length > 128 ||
             !actionScope.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')))
            throw new WidgetProtocolViolationException("Action input scope ID is invalid.");
        if (action.FocusedElementId is { } focusedElementId &&
            (focusedElementId.Length is 0 or > 128 ||
             !focusedElementId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')))
            throw new WidgetProtocolViolationException("Action focused element ID is invalid.");
        if (action.CommittedText is { } committed &&
            (committed.Length > ProtocolConstants.MaximumExtendedTextEntryLength ||
             committed.Any(char.IsControl)))
            throw new WidgetProtocolViolationException("Committed text is invalid or too long.");
    }

    private static void ValidateControllerInput(ControllerInputEvent input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Origin))
            throw new WidgetProtocolViolationException(
                "Controller input origin is not supported.");
        if (input.FocusedElementId is { Length: > 128 })
            throw new WidgetProtocolViolationException("Focused element ID is too long.");
        if (input.Sequence < 0 || input.MonotonicTimestampMicroseconds < 0 || input.SnapshotSequence < 0)
            throw new WidgetProtocolViolationException("Input sequence and timestamp cannot be negative.");
        if (input.RequestedValue is { } requested && !double.IsFinite(requested))
            throw new WidgetProtocolViolationException("Requested controller value must be finite.");
        if (input.Context == ControllerInputContext.DashboardQuickAction && input.SnapshotSequence <= 0)
            throw new WidgetProtocolViolationException(
                "Dashboard input requires a positive snapshot sequence.");
        if (input.Context == ControllerInputContext.OpenWidget &&
            (input.SnapshotSequence <= 0 || string.IsNullOrWhiteSpace(input.ActiveInputScopeId) ||
             input.ActiveInputScopeId.Length > 128 ||
             !input.ActiveInputScopeId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')))
            throw new WidgetProtocolViolationException(
                "Open-widget input requires a valid active scope ID and positive snapshot sequence.");
        if (input.Context == ControllerInputContext.PinnedSurface &&
            (input.SnapshotSequence <= 0 ||
             !IsBoundedIdentifier(input.ActiveInputScopeId) ||
             !IsBoundedIdentifier(input.FocusedElementId) ||
             !IsBoundedIdentifier(input.PinnedLayoutId) ||
             input.IsPinnedLayoutSelected is not null))
            throw new WidgetProtocolViolationException(
                "Pinned-surface input requires exact layout, scope, focus, and snapshot authority.");
        if (input.IsDockPanel && (input.Context != ControllerInputContext.PinnedLayoutSelection || input.IsPinnedLayoutSelected != true))
            throw new WidgetProtocolViolationException("Dock presentation requires a layout selection.");
        if(input.PinnedSelectionId is { } identity && (input.Context!=ControllerInputContext.PinnedLayoutSelection ||
            !Guid.TryParseExact(identity,"N",out _)))
            throw new WidgetProtocolViolationException("Pinned selection identity requires a selection notification.");
        if (input.Context == ControllerInputContext.PinnedLayoutSelection &&
            (input.IsPinnedLayoutSelected is null ||
             (input.IsPinnedLayoutSelected == true &&
              (string.IsNullOrWhiteSpace(input.PinnedLayoutId) ||
               input.PinnedLayoutId.Length > 128 ||
               !input.PinnedLayoutId.All(ch =>
                   char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')))))
            throw new WidgetProtocolViolationException(
                "Pinned layout selection input is invalid.");
    }

    private static bool IsBoundedIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    private static void ValidateHostState(WidgetLifecycleState state)
    {
        if (state is not (WidgetLifecycleState.Background or
            WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive))
            throw new WidgetProtocolViolationException(
                "Hosts may request only Background, Visible, or Interactive.");
    }

    internal static RuntimeRenderRequest ValidateRenderRequest(
        RenderPayload render)
    {
        var capabilities = render.UpdateCapabilities;
        capabilities ??= PresentationUpdateCapabilities.None;
        var none = capabilities.MaximumProtocolVersion == 0 &&
            capabilities.MaximumOperationsPerBatch == 0 &&
            capabilities.MaximumBatchBytes == 0;
        var bounded = capabilities.MaximumProtocolVersion ==
                ProtocolConstants.AtomicPresentationUpdateVersion &&
            capabilities.MaximumOperationsPerBatch is > 0 and
                <= ProtocolConstants.MaximumPresentationUpdateOperations &&
            capabilities.MaximumBatchBytes is > 0 and
                <= ProtocolConstants.MaximumPresentationUpdateBytes;
        if (!none && !bounded)
            throw new WidgetProtocolViolationException(
                "Presentation update capabilities are malformed or unsupported.");
        var transactionKind = !render.RequireCheckpoint
            ? WidgetPresentationTransactionKind.IncrementalUpdate
            : render.BaseSequence > 0
                ? WidgetPresentationTransactionKind.RecoveryCheckpoint
                : WidgetPresentationTransactionKind.OrdinaryCheckpoint;
        if (bounded && (render.RequireCheckpoint || render.BaseSequence <= 0 ||
                render.PresentationGeneration is not { Length: 32 or 64 } ||
                !render.PresentationGeneration.All(char.IsAsciiHexDigit)))
            throw new WidgetProtocolViolationException(
                "Presentation update admission is incomplete or malformed.");
        if (none && (!render.RequireCheckpoint || render.BaseSequence < 0 ||
                render.PresentationGeneration is not null))
            throw new WidgetProtocolViolationException(
                "Checkpoint render admission is malformed.");
        return new RuntimeRenderRequest(
            transactionKind,
            transactionKind == WidgetPresentationTransactionKind.IncrementalUpdate
                ? render.BaseSequence
                : 0,
            transactionKind == WidgetPresentationTransactionKind.RecoveryCheckpoint
                ? render.BaseSequence
                : 0,
            render.PresentationGeneration,
            capabilities);
    }

    private long NextPresentationSequence(long recoveryOriginSequence)
    {
        while (true)
        {
            var localSequence = Volatile.Read(ref _sequence);
            var origin = Math.Max(localSequence, recoveryOriginSequence);
            if (origin == long.MaxValue)
                throw new WidgetProtocolViolationException(
                    "Presentation sequence authority is exhausted.");
            var next = origin + 1;
            if (Interlocked.CompareExchange(ref _sequence, next, localSequence) ==
                localSequence)
                return next;
        }
    }


    private static string ValidateIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 ||
            !value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
            throw new ArgumentException("Widget instance ID is invalid.", nameof(value));
        return value;
    }

    private static string ValidatePipeName(string value)
    {
        const string localPrefix = "LOCAL\\";
        var suffix = value.StartsWith(localPrefix, StringComparison.Ordinal)
            ? value[localPrefix.Length..]
            : value;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 ||
            string.IsNullOrWhiteSpace(suffix) || suffix.Contains('\\') || value.Any(char.IsControl))
            throw new ArgumentException("Pipe name is invalid.", nameof(value));
        return value;
    }

    private static string SafeMessage(Exception exception)
    {
        if (exception is ProtocolValidationException validationException)
        {
            var firstError = validationException.Errors.FirstOrDefault();
            if (firstError is null) return "Widget protocol validation failed.";
            if (!WidgetWorkerDiagnosticLog.IsSafeValidationPath(firstError.Path) ||
                !WidgetWorkerDiagnosticLog.IsSafeValidationCode(firstError.Code))
                return "Widget protocol validation failed.";
            var (field, state, identifier) =
                WidgetWorkerDiagnosticLog.NormalizeIdentifierContext(
                    firstError.IdentifierContext);
            var context = field is not null && state is not null
                ? $"; field={field}; state={state}" +
                  (identifier is not null ? $"; identifier={identifier}" : string.Empty)
                : string.Empty;
            var diagnostic = $"Widget protocol validation failed at {firstError.Path} " +
                $"({firstError.Code}{context}).";
            return diagnostic.Length <=
                WidgetRuntimeProtocol.MaximumProtocolValidationDiagnosticMessageLength
                ? diagnostic
                : "Widget protocol validation failed.";
        }

        var message = exception.Message;
        if (message.Length > WidgetRuntimeProtocol.MaximumWorkerDiagnosticMessageLength)
            message = message[..WidgetRuntimeProtocol.MaximumWorkerDiagnosticMessageLength];
        return message.Replace(Environment.NewLine, " ", StringComparison.Ordinal);
    }

    private static string ErrorCode(Exception exception) =>
        exception is ProtocolValidationException
            ? WorkerErrorCodes.ProtocolValidationFailed
            : WorkerErrorCodes.RequestFailed;
}
