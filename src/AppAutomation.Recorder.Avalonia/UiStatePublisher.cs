using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using AppAutomation.Abstractions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AppAutomation.Recorder.Avalonia;

/// <summary>Declares UI-thread signals that invalidate an element's published state.</summary>
public sealed class UiStateWatch
{
    internal readonly HashSet<AvaloniaObject> Objects = new(ReferenceEqualityComparer.Instance);
    internal readonly List<Func<INotifyCollectionChanged?>> Collections = [];

    internal UiStateWatch() { }

    /// <summary>Observe changes on the controls or columns that determine the published facts.</summary>
    public UiStateWatch Observe(params AvaloniaObject[] sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);
            Objects.Add(source);
        }
        return this;
    }

    /// <summary>Observe membership changes. Observe the owner too if it can replace the collection.</summary>
    public UiStateWatch ObserveCollection(Func<INotifyCollectionChanged?> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Collections.Add(source);
        return this;
    }
}

/// <summary>
/// Publishes logical UI facts on a real, accessible ancestor. All callbacks, collection events
/// and public operations run on the owner's UI thread. Only use technical automation IDs.
/// </summary>
public sealed class UiStatePublisher : IDisposable
{
    private static readonly ConditionalWeakTable<Control, UiStatePublisher> Owners = new();
    private readonly Control _owner;
    private readonly string _scope;
    private readonly Func<bool> _isReady;
    private readonly Func<IEnumerable<UiStateFact>> _read;
    private readonly UiStateWatch _watch = new();
    private readonly HashSet<INotifyCollectionChanged> _collections = new(ReferenceEqualityComparer.Instance);
    private string? _instance;
    private string? _owned;
    private long _revision;
    private bool _queued;
    private bool _disposed;

    private UiStatePublisher(Control owner, string scope, Func<bool> isReady, Func<IEnumerable<UiStateFact>> read)
    {
        _owner = owner;
        _scope = scope;
        _isReady = isReady;
        _read = read;
    }

    /// <summary>
    /// Reserves an unused ItemStatus. No visual or accessibility properties other than the
    /// reserved status are changed. Unload suspends publication; Dispose removes it permanently.
    /// </summary>
    public static UiStatePublisher Attach(Control owner, Func<bool> isReady, Func<IEnumerable<UiStateFact>> read,
        Action<UiStateWatch>? watch = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(isReady);
        ArgumentNullException.ThrowIfNull(read);
        owner.VerifyAccess();
        var id = AutomationProperties.GetAutomationId(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (Owners.TryGetValue(owner, out _) || owner.IsSet(AutomationProperties.ItemStatusProperty)
            || BindingOperations.GetBindingExpressionBase(owner, AutomationProperties.ItemStatusProperty) is not null)
            throw new InvalidOperationException("State publication requires an unused ItemStatus on an existing element.");

        var publisher = new UiStatePublisher(owner, id, isReady, read);
        watch?.Invoke(publisher._watch);
        Owners.Add(owner, publisher);
        owner.Loaded += publisher.Loaded;
        owner.Unloaded += publisher.Unloaded;
        if (owner.IsLoaded) publisher.Start();
        return publisher;
    }

    private void Loaded(object? sender, RoutedEventArgs args) => Start();
    private void Unloaded(object? sender, RoutedEventArgs args) => Stop();

    private void Start()
    {
        if (_disposed || _instance is not null) return;
        _instance = Guid.NewGuid().ToString("N");
        _owner.PropertyChanged += OwnerChanged;
        foreach (var source in _watch.Objects) source.PropertyChanged += Changed;
        Write(false, []);
        Refresh(_instance);
    }

    private void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == AutomationProperties.AutomationIdProperty
            || args.Property == AutomationProperties.ItemStatusProperty && !OwnsSlot())
            Dispose();
    }

    private void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (sender != _owner || args.Property != AutomationProperties.ItemStatusProperty)
            Invalidate();
    }

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => Invalidate();

    /// <summary>Immediately revoke the old facts and schedule a fresh snapshot after UI changes settle.</summary>
    public void Invalidate()
    {
        _owner.VerifyAccess();
        if (_instance is not { } instance || _queued) return;
        _queued = true;
        Write(false, []);
        _owner.Dispatcher.Post(() => Refresh(instance), DispatcherPriority.Loaded);
    }

    private void Refresh(string? instance)
    {
        if (instance is null || instance != _instance) return;
        // Callbacks may pump the dispatcher. A nested refresh can finish and clear _queued
        // before this read returns; never publish this older result over the newer revision.
        var revision = _revision;
        _queued = false;
        UiStateFact[] facts;
        try
        {
            var current = new HashSet<INotifyCollectionChanged>(ReferenceEqualityComparer.Instance);
            foreach (var source in _watch.Collections)
                if (source() is { } collection) current.Add(collection);
            if (instance != _instance || revision != _revision) return;
            foreach (var previous in _collections.Where(c => !current.Contains(c)).ToArray())
            {
                previous.CollectionChanged -= ItemsChanged;
                _collections.Remove(previous);
            }
            foreach (var collection in current)
                if (_collections.Add(collection)) collection.CollectionChanged += ItemsChanged;

            if (!_isReady()) return;
            facts = _read().ToArray();
            if (!_isReady() || _queued || instance != _instance || revision != _revision) return;
            Write(true, facts);
        }
        catch (Exception)
        {
            // The previous Ready was revoked before the read. Keep Pending until a new
            // signal, without exposing application data from an exception in UIA.
        }
    }

    private bool OwnsSlot() =>
        BindingOperations.GetBindingExpressionBase(_owner, AutomationProperties.ItemStatusProperty) is null
        && (_owned is null ? !_owner.IsSet(AutomationProperties.ItemStatusProperty)
            : ReferenceEquals(_owned, AutomationProperties.GetItemStatus(_owner)));

    private void Write(bool ready, UiStateFact[] facts)
    {
        if (!OwnsSlot() || AutomationProperties.GetAutomationId(_owner) != _scope)
        {
            Dispose();
            return;
        }
        _owned = new UiStateSnapshot(_scope, _instance!, ++_revision, ready, facts).ToElementValue();
        AutomationProperties.SetItemStatus(_owner, _owned);
    }

    private void Stop()
    {
        if (_instance is null) return;
        _instance = null;
        _queued = false;
        _owner.PropertyChanged -= OwnerChanged;
        foreach (var source in _watch.Objects) source.PropertyChanged -= Changed;
        foreach (var collection in _collections) collection.CollectionChanged -= ItemsChanged;
        _collections.Clear();
        if (_owned is not null && OwnsSlot())
            _owner.ClearValue(AutomationProperties.ItemStatusProperty);
        _owned = null;
    }

    public void Dispose()
    {
        _owner.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _owner.Loaded -= Loaded;
        _owner.Unloaded -= Unloaded;
        Stop();
        Owners.Remove(_owner);
    }
}
