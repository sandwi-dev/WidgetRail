---
name: widgetrail-widget
description: Build, debug, test, package or review C# WidgetRail widgets with the public SDK, wrail and WRSS. Use for a new project, state and action bindings, permissions, controller navigation, collections, pins, dock flyouts, media, web sessions or a broken widget journey. For standalone WinUI applications use WinUI guidance instead.
---

# Build a WidgetRail widget

Identify the shipping project, manifest entry point and shortest useful journey. Include one interruption and return. Read the project's guidance. Keep the default one-button project small.
For ordinary controls start with `UI.Button("Refresh", Refresh, "refresh")` or a typed callback.
Use [command guidance](references/development.md) for captured targets and shared routes.

1. [Set up or identify a project](references/setup.md). Check the actual SDK before choosing APIs. The installed host, an external project and the current repository may be different versions.
2. Pick only the relevant guides. Start with a working generated profile and make one behavior observable at a time.
3. For interactive widgets, exercise a delayed command **while it is pending** on every supported surface. Check [stable feedback](references/regression-checks.md#feedback-and-surface-layout), then completion, refusal and recovery.
4. [Test and package](references/verify.md). Use typed scenario steps for edits. Trace an unresponsive button in an isolated preview. Check the [warning guide](references/development.md) for WR1001–WR1006. Distinguish real input from fakes.

| Author task | Start here |
| --- | --- |
| Make a button work, load data, prevent stale completions, wait for confirmation, ask for permission | [Commands and lifetimes](references/development.md) |
| Search a list, open details, go Back, restore the correct occurrence | [Navigation and collections](references/navigation.md) |
| Choose controls, WRSS, error recovery, modal layout or toast feedback | [Design](references/design.md) |
| Add an independent pin, dock flyout, shared player or website | [Surfaces](references/surfaces.md) |
| Review an existing widget or investigate a regression | [Review](references/review.md) and only the relevant parts of [regression checks](references/regression-checks.md) |

**Public examples.** [Reading list](examples/ReadingList.cs.txt) demonstrates typed edits and a saved target across a redraw. [Library](examples/Library.cs.txt) combines a bounded search, delayed details, Back, consent and a pin. [Level](examples/Level.cs.txt) handles an independently confirmed command. [Exercise both](references/verify.md) in a disposable external project. These recipes target the preview.53 development SDK 0.6.1-dev with template revision 6. For an older project read [the migration table](references/migration.md). Never infer support from the version label alone.

The widget supplies domain identity, data, policy and intent. Let the SDK own work coordination. The host owns native controls, measurement, focus completion, permission prompts and playback. Retain account, revision, occurrence and external write checks even with cancellation. Never depend on an internal helper just because a bundled widget uses it.
