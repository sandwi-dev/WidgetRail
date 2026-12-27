# Moving a widget to the preview.52 SDK

Use the matching 0.6.0-dev CLI, SDK and revision 6 template. Generate a sibling project, compare its project and feed settings and rebuild from source. Keep existing identity, manifest permissions and saved data. These are preview source changes. Older local feeds still compile against their original API.

Install the matching WidgetRail host before installing a new managed package. Preview.51 reports an unknown managedSdk field. Update WidgetRail if you see that message. If the new worker reports update_widget, rebuild the managed widget from source with the matching CLI or obtain its updated package. Reusing the old DLL or editing only its manifest cannot fix a missing method. Self-contained native workers and full-trust applications keep their own SDK.

| Previous pattern | Preferred path and behavior to preserve |
| --- | --- |
| M01. ControllerActionFailed | Listen once to ActionFailed. Use Widget.ActionQueueCapacity for the shared limit of 16 pending actions in place of ControllerActionQueueCapacity. The runtime reports worker failures independently. |
| M02. Plain resource Retry or forced EnsureLoaded | EnsureLoaded() uses the cache. Refresh() retries or reloads. Pages and cursors retry a specific request. |
| M03. RunLatestOwned and multiple RunLatest overloads | Operations.RunLatest(key, work, owner: token). Combine dependent owners with WidgetOperationScope.Combine. Keep serial writes and single-flight joins distinct. |
| M04. RunWhileActiveAsync and separate ticker methods | WidgetTicker.RunAsync with the active token. Choose periodic or WidgetTickSchedule.AfterCompletion. A timed mutation runs once. |
| M05. CreateNavigatorWithOptions and Navigate | CreateNavigator with named options. RestoreRoot restores remembered focus. NavigateRoot preserves focus or enters the requested group. Use the typed Scope with named optional arguments. |
| M06. Numeric collection Enter and Reveal or manual counters | Allocate CreateFocusRequest once per intent. EnterCollection focuses, RevealCollection scrolls, ReturnToCollection requests viewport restoration. Keep request identity across redraw. For a removed row use CollectionReturnFocus.Request with the surviving neighbor. |
| M07. Row command strings, position parsing and WidgetRowCommand | WidgetCollectionItems with actions.Bind, Capture and TryResolve. Keep occurrence identity distinct from track identity. For large collections use the indexed source. |
| M08. Positional pin interaction and SetAdaptiveIconAsync or SetDockIconAsync | Name the optional interaction argument. Use Rail.SetIconAsync with optional WidgetRailLayout. Preserve tall, wide and artwork variants. |
| M09. RemoveLinkAsync | CaptureLibrary.HideAsync hides a linked entry. Never replace with disk deletion. |
| M10. RequestMicrophoneAsync | RequestPermissionAsync with microphone kind on the web session. Retain independent Windows device checks. |
| M11. Watch helpers and SubscribeAsync | OpenSubscriptionAsync, take the initial snapshot after acknowledgment, drain ReadAllAsync and dispose. |
| M12. Scattered locks and publication | One immutable WidgetModel with UpdateIfCurrent for a simple screen. See [shared state guidance](development.md) for multiple related projections. |
| M13. Legacy broker permission fallback | RunPermissionActionAsync from an explicit gesture. Missing services fail closed. Check eligibility again at execution. |
| M14. ToastWithIcon and capture overloads | UI.Toast with the icon overload. Name preferred and allowedQualities in PrepareAsync. Keep a fixed preference constrained to explicit choices. |
| M15. Scenario Action and ExpectFocus | InvokeHandler bypasses the input queue. Prefer Press and WaitForActions for input. ExpectInitialFocus checks a declaration. Verify native focus separately. |
| M16. Direct broker types from the local package | Use typed HostServices or a public capability descriptor. Broker transport is a runtime dependency. Host wire types are infrastructure. |
| M17. Ordinary button and edit routers | Pass a method instead of the action string. Keep the control ID. Test with Press or AdmitAction and WaitForActions. Keep shared event, keyed row and indexed handlers where they carry extra context. |
| M18. Hand-built edits | Use EnterText, SelectOption or SetSlider. Scenario steps take the step ID first. WidgetTestHost methods take the widget and its latest RenderSnapshot first. |
| M19. Action trace | A successful direct callback reports executed. A custom raw handler reports dispatched. The base fallback reports unhandled. Keep external acknowledgements independent. |
