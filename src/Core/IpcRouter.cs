using System.Text.Json;
using ExileCompanion.Core.Modules;

namespace ExileCompanion.Core;

public sealed class IpcRouter : IIpcRegistry
{
    private readonly Dictionary<string, Func<JsonElement?, CancellationToken, Task<object?>>> _handlers = new(StringComparer.OrdinalIgnoreCase);

    public void Register(string action, Func<JsonElement?, CancellationToken, Task<object?>> handler)
    {
        _handlers[action] = handler;
    }

    public async Task<string> DispatchAsync(string rawJson, CancellationToken ct = default)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            var action = root.TryGetProperty("action", out var actEl) ? actEl.GetString() ?? "" : "";
            JsonElement? payload = root.TryGetProperty("payload", out var payEl) ? payEl.Clone() : null;

            if (!_handlers.TryGetValue(action, out var handler))
            {
                return JsonSerializer.Serialize(new
                {
                    id,
                    ok = false,
                    data = (object?)null,
                    error = new { code = "UNKNOWN_ACTION", message = $"Неизвестная команда IPC: {action}" }
                }, ConfigStore.JsonOpts);
            }

            var data = await handler(payload, ct);
            return JsonSerializer.Serialize(new { id, ok = true, data, error = (object?)null }, ConfigStore.JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                id,
                ok = false,
                data = (object?)null,
                error = new { code = "INTERNAL_ERROR", message = ex.Message }
            }, ConfigStore.JsonOpts);
        }
    }
}
