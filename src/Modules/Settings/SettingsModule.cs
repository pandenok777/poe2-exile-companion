using ExileCompanion.Core;
using ExileCompanion.Core.Modules;

namespace ExileCompanion.Modules.Settings;

public sealed class SettingsModule : ICompanionModule
{
    public string Id => "settings";
    public string DisplayName => "База и Настройки";
    public string IconId => "settings";
    public int NavOrder => 900;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("data.getStatus", (_, _) => Task.FromResult<object?>(new
        {
            general = _ctx.Config.GetSection("general").DeepClone(),
            economy = new
            {
                _ctx.Economy.Current.League,
                _ctx.Economy.Current.UpdatedAtUtc,
                _ctx.Economy.Current.DivineToChaos,
                _ctx.Economy.Current.DivineToExalted,
                _ctx.Economy.Current.AvailableLeagues,
                itemCount = _ctx.Economy.Current.Items.Count
            },
            offsetsExists = File.Exists(_ctx.Config.OffsetsPath),
            offsetsContent = File.Exists(_ctx.Config.OffsetsPath) ? File.ReadAllText(_ctx.Config.OffsetsPath) : "{}"
        }));

        ipc.Register("data.saveGeneral", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateSection("general", payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("data.saveOffsets", (payload, _) =>
        {
            var raw = payload?.GetProperty("content").GetString() ?? "{}";
            File.WriteAllText(_ctx.Config.OffsetsPath, raw);
            return Task.FromResult<object?>(new { saved = true });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }
    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();
    public ModuleStatusSnapshot GetStatus() => new(ModuleHealthState.Idle, "ОК");
    public void Dispose() { }
}
