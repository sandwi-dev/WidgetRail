using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public static class WidgetWebSessionMicrophoneCapabilities
{
    public static WidgetCapabilityOperation<WebSessionCommand, WebSessionReply> Request { get; } =
        new(WidgetWebSessionCapabilities.CapabilityId,"web-session.microphone");
}
