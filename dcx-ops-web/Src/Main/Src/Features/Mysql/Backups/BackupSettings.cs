using System.Text.Json;
using System.Text.Json.Nodes;
using Main.Core.Common;
using Main.Core.Config;
using Main.Core.Scheduling;

namespace Main.Features.Mysql.Backups;

/// <summary>Changes "backup" of the entries of "mysqlTargets".</summary>
public sealed class BackupSettings(IConfigStore configStore, DumpBucket bucket)
{
    private const string Section = "mysqlTargets", Field = "backup";

    /// <summary>All of it is replaced, apart from fields that this version does not know.</summary>
    public void Save(string target, BackupConfig form)
    {
        BackupConfig clean = Complete(form);
        if (clean.Enabled)
        {
            RequireUsable(clean);
        }

        Change(target, entry =>
        {
            JsonObject backup = entry[Field] as JsonObject ?? [];
            JsonNode? formerNames = backup["formerNames"]?.DeepClone();
            foreach (string name in typeof(BackupConfig).GetProperties().Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name)))
            {
                backup.Remove(name); // an empty field is not written, so an old value would stay
            }

            ConfigText.Merge(backup, clean);
            if (formerNames != null)
            {
                backup["formerNames"] = formerNames;
            }

            entry[Field] = backup.DeepClone();
        });
    }

    public void SetEnabled(string target, bool enabled)
    {
        BackupConfig backup = configStore.Config.FindMysqlTarget(target)?.Backup ?? throw ApiException.NotFound($"No backups are set up for \"{target}\".");
        if (enabled)
        {
            RequireUsable(backup);
        }

        Change(target, entry => ((JsonObject)entry[Field]!)["enabled"] = enabled);
    }

    /// <summary>The files stay.</summary>
    public void Remove(string target) => Change(target, entry => entry.Remove(Field));

    /// <summary>With the checks for saving, for what comes from the form.</summary>
    public static BackupConfig Complete(BackupConfig form)
    {
        List<string> databases = (form.Databases ?? []).Select(name => name.Trim()).Where(name => name.Length > 0).Distinct().ToList();
        databases.ForEach(name => MysqlNames.CheckDatabase(name));
        var clean = new BackupConfig
        {
            Enabled = form.Enabled,
            Schedule = ScheduleTimes.Clean(form.Schedule),
            Databases = databases.Count == 0 || form.AllDatabases ? null : databases,
            AllDatabases = form.AllDatabases,
            Upload = form.Upload,
            KeepLocal = form.Upload && form.KeepLocal,
            KeepLast = form.KeepLast,
            KeepDays = form.KeepDays,
            KeepWeeks = form.KeepWeeks,
            KeepMonths = form.KeepMonths,
            IncludeManual = form.IncludeManual,
            Notify = form.Notify,
            NotifySuccess = form.NotifySuccess,
            NotifyAfterSkips = form.NotifyAfterSkips,
            OverdueHours = form.OverdueHours,
        };
        return clean.FindProblem() is { } problem ? throw ApiException.BadRequest(problem) : clean;
    }

    private void RequireUsable(BackupConfig backup)
    {
        if (backup.FindProblem() is { } problem)
        {
            throw ApiException.BadRequest(problem);
        }

        if (backup.Upload)
        {
            bucket.RequireConfigured();
        }
    }

    private void Change(string target, Action<JsonObject> change) => configStore.Update(text =>
    {
        JsonArray targets = ConfigText.GetSection(text, Section) as JsonArray ?? [];
        change(targets.OfType<JsonObject>().FirstOrDefault(entry => entry["name"]?.GetValue<string>() == target) ?? throw ApiException.NotFound($"There is no mysql target \"{target}\" in the config file."));
        return ConfigText.SetSection(text, Section, targets);
    });
}
