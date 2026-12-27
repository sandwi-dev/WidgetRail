using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>A short-lived binder supplied only while building a finite row.</summary>
public sealed class WidgetItemActions
{
    private readonly string _suffix;
    private readonly Dictionary<string, string> _actions = new(StringComparer.Ordinal);
    private bool _sealed;

    internal WidgetItemActions(long identity) => _suffix = "." + identity.ToString("x", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A visual identity local to this occurrence and owner. Use
    /// when an index can identify a different item after replacing the list.</summary>
    public string ElementId(string prefix)
    {
        StableIdentifier.Validate(prefix, nameof(prefix));
        var id = prefix + _suffix;
        StableIdentifier.Validate(id, nameof(prefix));
        return id;
    }

    /// <summary>Bind a verb to this occurrence. The result is opaque to the widget.</summary>
    public string Bind(string command)
    {
        if (_sealed) throw new InvalidOperationException("Bind commands inside the row factory.");
        StableIdentifier.Validate(command, nameof(command));
        var id = command + _suffix;
        StableIdentifier.Validate(id, nameof(command));
        _actions[id] = command;
        return id;
    }

    internal void Seal() => _sealed = true;
    internal string? Resolve(string actionId) => _actions.GetValueOrDefault(actionId);
}

internal static class WidgetItemIdentity
{
    private static long _next;
    internal static long Next() => Interlocked.Increment(ref _next);
}

/// <summary>A current occurrence matched at command execution, not the old render input.</summary>
public readonly record struct WidgetItemAction<TItem>(string Command, TItem Item, int Index);

/// <summary>
/// Reuses immutable keyed item declarations across collection captures. Store
/// one instance on the widget. TItem must contain every render input (including
/// selection/playback flags); the factory must not read changing ambient state.
/// Equality determines whether the item needs rebuilding. Mutable inputs require
/// an explicit Clear before capture. This cache owns no data loading or host UI.
/// </summary>
public sealed class WidgetCollectionItems<TItem> where TItem : notnull
{
    private sealed record Entry(TItem Input, WidgetElement Element, int Index, long Identity, WidgetItemActions Actions);
    private readonly PinnedLayoutHandle? _selection;
    private readonly bool _requirePosition;
    private readonly bool _cursorItems;
    private readonly Func<TItem, string, bool>? _eligible;
    private CancellationToken _owner;
    private object? _revision;
    private CancellationToken _selectionToken;
    private readonly object _gate = new();
    private readonly Func<TItem, WidgetCollectionItemKey> _key;
    private readonly Func<TItem, WidgetItemActions, WidgetElement> _render;
    private readonly IEqualityComparer<TItem> _comparer;
    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private bool _capturing;

    public WidgetCollectionItems(Func<TItem, WidgetCollectionItemKey> itemKey,
        Func<TItem, WidgetItemActions, WidgetElement> renderItem,
        PinnedLayoutHandle? selection = null, bool requirePosition = false,
        Func<TItem, string, bool>? eligible = null, bool cursorItems = false,
        IEqualityComparer<TItem>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(itemKey);
        ArgumentNullException.ThrowIfNull(renderItem);
        _key = itemKey;
        _render = renderItem;
        _selection = selection;
        _requirePosition = requirePosition;
        _eligible = eligible;
        _cursorItems = cursorItems;
        _comparer = comparer ?? EqualityComparer<TItem>.Default;
    }

    /// <summary>
    /// Atomically captures one bounded logical window, retaining only its items.
    /// Reordering reuses declarations by key. A failed key/factory/validation step
    /// leaves the previous cache intact. Previously returned captures stay valid.
    /// </summary>
    public IReadOnlyList<WidgetElement> Capture(IReadOnlyList<TItem> items, object? revision = null,
        CancellationToken owner = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > ProtocolConstants.MaximumCursorCollectionItems)
            throw new ArgumentOutOfRangeException(nameof(items), "Collection exceeds the retained descriptor limit.");
        lock (_gate)
        {
            if (_capturing) throw new InvalidOperationException("Collection factories cannot recursively capture or clear their cache.");
            _capturing = true;
            try
            {
                var inputs = items.ToArray();
                if (inputs.Length > ProtocolConstants.MaximumCursorCollectionItems)
                    throw new ArgumentOutOfRangeException(nameof(items));
                var keys = new string[inputs.Length];
                var unique = new HashSet<string>(StringComparer.Ordinal);
                for (var index = 0; index < inputs.Length; index++)
                {
                    ArgumentNullException.ThrowIfNull(inputs[index]);
                    keys[index] = _key(inputs[index]).Value;
                    StableIdentifier.Validate(keys[index], nameof(items));
                    if (!unique.Add(keys[index])) throw new ArgumentException("Collection item keys must be unique.", nameof(items));
                }
                var selected = _selection?.SelectionCancellationToken ?? default;
                var current = selected == _selectionToken && _owner == owner && Equals(revision, _revision);
                var next = new Dictionary<string, Entry>(inputs.Length, StringComparer.Ordinal);
                var elements = new WidgetElement[inputs.Length];
                for (var index = 0; index < inputs.Length; index++)
                {
                    var key = keys[index];
                    _entries.TryGetValue(key, out var entry);
                    bool reuse = current && entry is not null && (!_requirePosition || index == entry.Index);
                    if (!reuse || !_comparer.Equals(entry!.Input, inputs[index]))
                    {
                        long identity = reuse ? entry!.Identity : WidgetItemIdentity.Next();
                        var actions = new WidgetItemActions(identity);
                        WidgetElement element;
                        try { element = _render(inputs[index], actions) ?? throw new InvalidOperationException("Collection factory returned null."); }
                        finally { actions.Seal(); }
                        var node = element.ToProtocolNode();
                        if (node.CollectionItemKey is { } declaredKey && declaredKey != key)
                            throw new ArgumentException("Row declares a different occurrence key.", nameof(items));
                        if (_cursorItems)
                        {
                            if (node.Kind is not (ViewNodeKind.Button or ViewNodeKind.ActionSurface) ||
                                node.VisibleWhen is not (null or ResponsiveVisibility.Always))
                                throw new ArgumentException("Cursor items must be always-present buttons or action surfaces.", nameof(items));
                            node = node with { CollectionItemKey = key };
                        }
                        var count = 0;
                        node = WidgetDeclarationSnapshot.Freeze(node, 1, ref count);
                        entry = new Entry(inputs[index], new CapturedElement(element, node), index, identity, actions);
                    }
                    next.Add(key, entry);
                    elements[index] = entry.Element;
                }
                _entries = next;
                _owner = owner;
                _revision = revision;
                _selectionToken = selected;
                return Array.AsReadOnly(elements);
            }
            finally { _capturing = false; }
        }
    }

    /// <summary>
    /// Match a displayed action to exactly one current item. Call under the same
    /// state owner as the mutation. Revision must represent membership or domain
    /// authority, never unrelated metadata. No provider work runs under this lock.
    /// </summary>
    public bool TryResolve(string actionId, IReadOnlyList<TItem> currentItems, out WidgetItemAction<TItem> action,
        object? revision = null)
    {
        ArgumentNullException.ThrowIfNull(actionId);
        ArgumentNullException.ThrowIfNull(currentItems);
        action = default;
        lock (_gate)
        {
            if (_capturing || currentItems.Count > ProtocolConstants.MaximumCursorCollectionItems ||
                _owner.IsCancellationRequested || _selectionToken.IsCancellationRequested ||
                _selectionToken != (_selection?.SelectionCancellationToken ?? default) || !Equals(_revision, revision)) return false;
            int match = -1;
            string? command = null;
            for (int i = 0; i < currentItems.Count; i++)
            {
                var key = _key(currentItems[i]).Value;
                if (!_entries.TryGetValue(key, out var entry) || entry.Actions.Resolve(actionId) is not { } verb) continue;
                if (match != -1 || _requirePosition && entry.Index != i) return false;
                match = i;
                command = verb;
            }
            if (match < 0 || _eligible?.Invoke(currentItems[match], command!) == false) return false;
            action = new(command!, currentItems[match], match);
            return true;
        }
    }

    /// <summary>Releases retained declarations; existing captures remain immutable.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (_capturing) throw new InvalidOperationException("Collection factories cannot clear their cache.");
            _entries = new(StringComparer.Ordinal);
            _owner = _selectionToken = default;
            _revision = null;
        }
    }

    private sealed record CapturedElement : WidgetElement
    {
        private readonly ViewNode _node;
        internal CapturedElement(WidgetElement source, ViewNode node) : base(source.Id)
        {
            _node = node;
            RequiredStyleClasses = source.RequiredStyleClasses;
            AuthorStyleClasses = source.AuthorStyleClasses;
        }
        internal override ViewNode ToProtocolNode() => _node with { Id = Id, StyleClasses = StyleClasses };
    }
}
