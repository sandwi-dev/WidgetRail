# Routes and input scopes

A route describes which page is open. An input scope describes which controls
and shortcuts are eligible to receive input. They work together, but are not
the same as the focused control.

For the visible tabs, rail, and header around those routes, use
[NavigationShell and presentation composition](presentation-composition.md).

## Use a navigator

`WidgetNavigator<TRoute>` owns a route stack and exposes the current navigation
snapshot. Define a small route type for your pages, such as Home and Library,
then render the current route.

Give pages stable scope IDs. A Back action can then leave a nested page before
returning from the widget to the tray. Do not make unrelated pages share control
IDs just because their headers look similar.

## Keyboard Back

On the main widget surface, an unhandled **Escape** uses the active page’s
pressed **B** shortcut. Call `navigator.Scope(snapshot, root)` to supply that
shortcut on nested pages. Keep one non-repeating B binding on the scope root.
A child binding takes precedence and prevents Escape from invoking the page
shortcut. Indexed rows use the same validated input and return-focus path
as controller Back.

Editors, menus, dialogs, browser input, fullscreen media and interactive pins
keep their own Escape behavior. Holding Escape cannot pop multiple pages.
With no eligible page shortcut the host does not send a raw B press.

## Cancel route-specific work

A request started for one route should not replace content after the user has
left it. Use the navigator's route lifetime for that work. Root-route activation
also has its own cancellation token in the navigation snapshot.

Persistent model or resource state can outlive a page when that is intentional.
For example, returning from a playlist can restore the library selection without
requiring the playlist itself to reopen at its old track.

## Initial and remembered focus

Choose a useful entry control for a fresh page. After ordinary data updates,
preserve a still-valid focused item. A loading update is not a reason to reissue
a request for the search box.

If a refresh starts a new collection, let the collection reset signal handle
its position. If no refresh occurs, a retained route can keep loaded content and
focus. Keep that choice explicit and avoid overlapping restoration mechanisms.

See [`WidgetNavigator.cs`](../../src/WidgetSdk/WidgetNavigator.cs) for options,
route bounds, and methods. [`NavigationShell.cs`](../../src/WidgetSdk/NavigationShell.cs)
contains shared page-shell composition helpers.

## Return from an indexed row

`PushFromCollectionAction(route, action, source.Descriptor)` captures the opening
occurrence on the bounded stack. Back allocates a `CollectionReturnFocus` intent
in the navigation snapshot. Render its `Resolve(collectionId, source.Descriptor)`
result as `WidgetView.FocusGroupEntryRequest`. Resolution returns null if the
collection/query changed or the index disappeared; content-only refreshes retain
identity. The resolved request asks the host to restore compatible viewport memory
(protocol 101); it does not carry pixel offsets or retain native controls in the
widget. Domain routing and remapping a removed item remain explicit widget decisions.

`TryHandleBack` remembers `action.FocusedElementId` by default. Supply its optional
source-focus override only when you deliberately want a different return control.
