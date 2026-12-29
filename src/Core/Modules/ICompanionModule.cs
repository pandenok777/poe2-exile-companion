using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCompanion.Economy;

namespace ExileCompanion.Core.Modules;

public enum ModuleHealthState { Idle, Active, Warning, Error }

public record ModuleStatusSnapshot(ModuleHealthState State, string Label, string? Detail = null);

public record TrayMenuAction(string Label, Action Execute, Func<bool>? IsChecked = null);

public interface IIpcRegistry
{
    void Register(string action, Func<JsonElement?, CancellationToken, Task<object?>> handler);
}

public interface IHotkeyRegistry
{
    bool Register(string ownerModuleId, string name, uint modifiers, uint virtualKey, Action callback);
    void UnregisterOwner(string ownerModuleId);
}

public interface IEventBus
{
    void Subscribe<T>(Action<T> handler);
    void Publish<T>(T evt);
}

public record PriceOverlayOpenedEvent(bool IsOpen);
public record GameFocusChangedEvent(bool IsGameFocused, int ProcessId);
public record ThemeChangedEvent(string Slot, string ThemeId);
public record AltarDetectedEvent(int ItemCount, double TopItemDiv);
public record PriceCheckedEvent(string ItemName, double EstimatedDiv, bool IsWaystone, bool IsTablet);

public interface IUiPushChannel
{
    void Push(string eventName, object? data);
}

public sealed class SimpleEventBus : IEventBus
{
    private readonly Dictionary<Type, List<Delegate>> _handlers = new();
    private readonly object _lock = new();

    public void Subscribe<T>(Action<T> handler)
    {
        lock (_lock)
        {
            if (!_handlers.TryGetValue(typeof(T), out var list))
            {
                list = new List<Delegate>();
                _handlers[typeof(T)] = list;
            }
            list.Add(handler);
        }
    }

    public void Publish<T>(T evt)
    {
        List<Delegate> snapshot;
        lock (_lock)
        {
            if (!_handlers.TryGetValue(typeof(T), out var list)) return;
            snapshot = new List<Delegate>(list);
        }
        foreach (var d in snapshot)
        {
            try { ((Action<T>)d)(evt); } catch { /* isolate subscribers */ }
        }
    }
}

public sealed class ModuleContext
{
    public required string AppDir { get; init; }
    public required bool IsAdmin { get; init; }
    public required ConfigStore Config { get; init; }
    public required EconomySyncService Economy { get; init; }
    public required IEventBus Events { get; init; }
    public required IUiPushChannel UiPush { get; init; }
    public required Action<string> Log { get; init; }
}

public interface ICompanionModule : IDisposable
{
    string Id { get; }
    string DisplayName { get; }
    string IconId { get; }
    int NavOrder { get; }
    bool RequiresAdmin { get; }
    bool EnabledByDefault { get; }

    Task InitializeAsync(ModuleContext ctx, CancellationToken ct);
    void RegisterIpcHandlers(IIpcRegistry ipc);
    void RegisterHotkeys(IHotkeyRegistry hotkeys);
    IReadOnlyList<TrayMenuAction> GetTrayActions();
    ModuleStatusSnapshot GetStatus();
}

public sealed class ModuleRegistry : IDisposable
{
    private readonly List<ICompanionModule> _modules = new();
    public IReadOnlyList<ICompanionModule> Modules => _modules;

    public void RegisterBuiltIn(ICompanionModule module)
    {
        _modules.Add(module);
        _modules.Sort((a, b) => a.NavOrder.CompareTo(b.NavOrder));
    }

    public ICompanionModule? Get(string id) => _modules.FirstOrDefault(m => m.Id == id);

    public void Dispose()
    {
        foreach (var m in _modules)
        {
            try { m.Dispose(); } catch { }
        }
    }
}
