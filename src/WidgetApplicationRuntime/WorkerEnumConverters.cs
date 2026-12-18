using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetRuntime;

// Closed enum types preserve the wire naming and integer policy under Native AOT.
internal static class WorkerEnumConverters
{
    internal static void Add(JsonSerializerOptions options, bool allowIntegers)
    {
        void AddEnum<T>() where T : struct, Enum =>
            options.Converters.Add(new JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegers));
        AddEnum<WidgetRail.WidgetSdk.ActionSheetItemTone>();
        AddEnum<WidgetRail.WidgetSdk.AlertTone>();
        AddEnum<WidgetRail.WidgetSdk.CardVariant>();
        AddEnum<WidgetRail.WidgetSdk.ControllerInputContext>();
        AddEnum<WidgetRail.WidgetSdk.ControllerInputOrigin>();
        AddEnum<WidgetRail.WidgetSdk.IconButtonSize>();
        AddEnum<WidgetRail.WidgetSdk.IconButtonVariant>();
        AddEnum<WidgetRail.WidgetSdk.StatusTone>();
        AddEnum<WidgetRail.WidgetSdk.TextSuggestionMatchField>();
        AddEnum<WidgetRail.WidgetSdk.ToastTone>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLaunchObservationState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLaunchOverlayBehavior>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryAction>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryArtworkFallback>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryArtworkRole>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryAvailabilityState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryKind>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryOperationKind>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibraryOperationState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibrarySortOrder>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibrarySourceAccountState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAppLibrarySourceHealth>();
        AddEnum<WidgetRail.WidgetSdk.WidgetArtworkContentType>();
        AddEnum<WidgetRail.WidgetSdk.WidgetAudioDeviceDirection>();
        AddEnum<WidgetRail.WidgetSdk.WidgetBluetoothDiscoveryState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetBluetoothPairingOutcome>();
        AddEnum<WidgetRail.WidgetSdk.WidgetBluetoothRadioState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetBluetoothUnpairingOutcome>();
        AddEnum<WidgetRail.WidgetSdk.WidgetCommandPolicy>();
        AddEnum<WidgetRail.WidgetSdk.WidgetCursorDirection>();
        AddEnum<WidgetRail.WidgetSdk.WidgetDiscoveredDuplicatePolicy>();
        AddEnum<WidgetRail.WidgetSdk.WidgetFocusTargetState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetIndexedSelectionFailure>();
        AddEnum<WidgetRail.WidgetSdk.WidgetLifecycleState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetLoadedCollectionChange>();
        AddEnum<WidgetRail.WidgetSdk.WidgetMediaPlaybackStatus>();
        AddEnum<WidgetRail.WidgetSdk.WidgetMediaSessionCommand>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNavigationResult>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkConnectionAttemptState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkConnectionDetailsConnectivity>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkConnectionDetailsState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkConnectivity>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkDetailsAccess>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkTransportKind>();
        AddEnum<WidgetRail.WidgetSdk.WidgetNetworkWirelessAvailability>();
        AddEnum<WidgetRail.WidgetSdk.WidgetOperationAdmission>();
        AddEnum<WidgetRail.WidgetSdk.WidgetOperationLifetime>();
        AddEnum<WidgetRail.WidgetSdk.WidgetOperationStatus>();
        AddEnum<WidgetRail.WidgetSdk.WidgetOutOfBandCommandAdmission>();
        AddEnum<WidgetRail.WidgetSdk.WidgetOutOfBandObservationAdmission>();
        AddEnum<WidgetRail.WidgetSdk.WidgetPageDirection>();
        AddEnum<WidgetRail.WidgetSdk.WidgetPagedResourceStatus>();
        AddEnum<WidgetRail.WidgetSdk.WidgetRecentActivityKind>();
        AddEnum<WidgetRail.WidgetSdk.WidgetResourceStatus>();
        AddEnum<WidgetRail.WidgetSdk.WidgetViewportRecoveryResult>();
        AddEnum<WidgetRail.WidgetSdk.WidgetWifiRadioState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetWifiScanState>();
        AddEnum<WidgetRail.WidgetSdk.WidgetWifiSecurityKind>();
    }
}
