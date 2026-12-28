using Main.Core.Common;
using Main.Core.Config;
using Main.Features.Notifications.Status;

namespace Main.Features.Notifications;

/// <summary>Who is silent for a while. Kept in the data folder: it is about now and this PC, not a setting that travels.</summary>
public sealed class NotificationMutes
{
    private readonly IConfigStore _configStore;
    private readonly TimeProvider _time;
    private readonly string _file;
    private readonly object _lock = new();
    private Stored _stored;

    public NotificationMutes(AppPaths paths, IConfigStore configStore, TimeProvider time)
    {
        (_configStore, _time) = (configStore, time);
        _file = Path.Combine(paths.DataDir, "notifications", "mutes.json");
        _stored = DataFile.Read<Stored>(_file) ?? new Stored(null, []);
    }

    private sealed record Stored(Mute? All, Dictionary<string, Mute> Projects, Dictionary<string, Mute>? Items = null);

    public MuteState Get()
    {
        lock (_lock)
        {
            return new MuteState(IsOver(_stored.All) ? null : _stored.All, Open(_stored.Projects), Open(_stored.Items));
        }
    }

    public MuteState Set(MuteRequest request)
    {
        if (request.Minutes is <= 0 or > 60 * 24 * 366)
        {
            throw ApiException.BadRequest("Mute for at least a minute, and for a year at most.");
        }

        if (request.Project != null && request.Muted && _configStore.Config.FindProject(request.Project) == null)
        {
            throw ApiException.NotFound($"No project \"{request.Project}\" in the config.");
        }

        if (request.Item != null && request.Muted && !StatusNotifySettings.Read(_configStore.Config).ContainsKey(request.Item))
        {
            throw ApiException.NotFound($"\"{request.Item}\" is not in the config.");
        }

        Mute? mute = request.Muted ? new Mute(request.Minutes is { } minutes ? _time.GetUtcNow().UtcDateTime.AddMinutes(minutes) : null) : null;
        lock (_lock)
        {
            MuteState now = Get();
            Dictionary<string, Mute> projects = new(now.Projects), items = new(now.Items);
            if (request.Item != null)
            {
                Change(items, request.Item);
            }
            else if (request.Project != null)
            {
                Change(projects, request.Project);
            }

            _stored = new Stored(request.Project == null && request.Item == null ? mute : now.All, projects, items);

            DataFile.Write(_file, _stored);
            return Get();
        }

        void Change(Dictionary<string, Mute> mutes, string name)
        {
            mutes.Remove(name);
            if (mute != null)
            {
                mutes[name] = mute;
            }
        }
    }

    /// <param name="items">Ids of status items; silent when all of them are.</param>
    public EMuted? Find(string? project, IReadOnlyList<string>? items = null)
    {
        MuteState now = Get();
        return now.All != null ? EMuted.All
            : project != null && now.Projects.ContainsKey(project) ? EMuted.Project
            : items is { Count: > 0 } && items.All(now.Items.ContainsKey) ? EMuted.Item : null;
    }

    private Dictionary<string, Mute> Open(Dictionary<string, Mute>? mutes) => (mutes ?? []).Where(item => !IsOver(item.Value)).ToDictionary();

    private bool IsOver(Mute? mute) => mute == null || mute.Until <= _time.GetUtcNow().UtcDateTime;
}
