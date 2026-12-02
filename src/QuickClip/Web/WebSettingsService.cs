using System.Text.Json;
using QuickClip.Recording;

namespace QuickClip.Web;

/// <summary>Explicit, allow-listed setting mutations through the existing settings store and recorder.</summary>
internal sealed class WebSettingsService(AppSettings settings, Func<bool> save,
    Func<bool,Task<bool>> changeRecording, Func<Task> applyRecording, Action applyTheme)
{
    private readonly SemaphoreSlim _gate = new(1,1);

    internal async Task<SettingsDto> ApplyAsync(JsonElement p, CancellationToken ct)
    {
        if(p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Count()!=2 ||
            !p.TryGetProperty("name",out var name) || name.ValueKind!=JsonValueKind.String ||
            !p.TryGetProperty("value",out var value)) throw Invalid();
        string key = name.GetString()!;
        await _gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            switch(key)
            {
                case "recordingEnabled":
                    if(value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
                    if(!await changeRecording(value.GetBoolean())) throw SaveFailed();
                    break;
                case "recordFps":
                    if(value.ValueKind!=JsonValueKind.Number || !value.TryGetInt32(out int fps) || !RecordingPresets.FrameRates.Contains(fps)) throw Invalid();
                    if(settings.RecordFps==fps) break;
                    var beforeFps=settings.RecordFps;
                    settings.RecordFps=fps;
                    if(!save()){settings.RecordFps=beforeFps;throw SaveFailed();}
                    if(settings.RecordingEnabled) await applyRecording();
                    break;
                case "overlapMode":
                    if(value.ValueKind!=JsonValueKind.String || value.GetString() is not ("Separate" or "ExtendPrevious" or "CombineAfterRecording")) throw Invalid();
                    var overlap=Enum.Parse<ReplayOverlapMode>(value.GetString()!);
                    if(settings.OverlapMode==overlap) break;
                    var beforeMode=settings.OverlapMode;
                    settings.OverlapMode=overlap;
                    if(!save()){settings.OverlapMode=beforeMode;throw SaveFailed();}
                    break;
                case "theme":
                    if(value.ValueKind!=JsonValueKind.String || value.GetString() is not ("Dark" or "Light" or "Amoled")) throw Invalid();
                    var choice=value.GetString()!;
                    if(settings.Theme==choice) break;
                    var beforeTheme=settings.Theme;
                    settings.Theme=choice;
                    if(!save()){settings.Theme=beforeTheme;throw SaveFailed();}
                    applyTheme();
                    break;
                default: throw Invalid();
            }
            return AppSnapshotMapping.Settings(settings);
        }
        finally { _gate.Release(); }
    }

    private static BridgeException Invalid()=>new(BridgeError.InvalidParams("Unsupported setting or value."));
    private static BridgeException SaveFailed()=>new(BridgeError.Unavailable("Could not save the setting. The previous value was retained."));
}
