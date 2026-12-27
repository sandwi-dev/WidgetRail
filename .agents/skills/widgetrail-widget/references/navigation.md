# Navigation and collection choices

**Public SDK.** Start with the multipage template and [Library](../examples/Library.cs.txt). Keep navigation state in CreateNavigator. Put the route’s controls inside its Scope, set ActiveInputScopeId and give the route a valid InitialFocusId. Return via Back, using the navigator’s saved target or a stable fallback when deleted. A modal has its own input scope and restores its opener when dismissed. Avoid maintaining a second history in widget fields.

| Data | Mechanism | Decisive check |
| --- | --- | --- |
| Few finite actions | Stable IDs and buttons in a stack or UI.VerticalScroll | Reorder without changing the identity of surviving controls |
| Existing loaded list | Typed loaded collection callbacks | Select the second occurrence of the same recording |
| Large or remote list | Indexed collection, bounded row provider and query generation | Move multiple screens, open details, reorder, return and inspect first Down |
| Detail from indexed row | PushFromCollectionAction and collection return focus | Preserve the saved occurrence and viewport. If gone, choose a fallback |
| Deliberate current-row entry | WidgetFocusRequest targeting the live occurrence | Verify the native row is actually visible. Do not reissue on progress ticks |

**Complete in-memory data.** CreateLoadedCollection takes a source ID, query identity, context, items and WidgetLoadedCollectionOptions. Supply ItemKey, RenderItem and OnAction. Publish a new identity on account or filter changes. Use source.IndexOf(key, priorIndex) on return. A key lookup never authorizes reusing an old query. If the occurrence is gone, choose an enabled visible fallback. Never leave InitialFocusId pointing at a filtered-out element. Give temporary details an explicit reactivation policy. Resume the lookup if still useful, or return to the list like Library.

Use a unique occurrence key even when two records have the same title, URI or file. Keep a row’s stable visual ID independent of the revisions that invalidate a command. Never recover behavior from labels, CSS classes or child indices. Use WRSS and the framework’s focus padding. Check keyboard and controller traversal, including the first movement after opening. Keep text accessible at the smallest supported presentation size.

[Navigation](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/developers/navigation.md) · [Collections](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/reference/collections.md) · [Styles](https://github.com/sandwi-dev/WidgetRail/blob/main/docs/developers/styling.md)
