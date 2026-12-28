using Main.Core.Common;
using Main.Core.Config;
using Microsoft.AspNetCore.Mvc;

namespace Main.Features.Logs.Alerts;

/// <summary>How the rules are doing. They themselves are in the list "logAlerts" of a project and changed like everything there.</summary>
[ApiController]
[Route("api/logs/alerts")]
public sealed class LogAlertsController(IConfigStore configStore, LogWatcher watcher, AlertStore store, RuleTester tester, TimeProvider time) : ControllerBase
{
    [HttpGet]
    public AlertOverview Get()
    {
        DateTime now = time.GetUtcNow().UtcDateTime;
        List<WatchedLog> logs = watcher.GetWatched().Select(item =>
        {
            (LogPlace place, WatchStatus status) = (item.Watcher.Place, item.Watcher.Status);
            return new WatchedLog(place.Project.Id, place.Service.Name, place.Environment.Name, place.Source.Name, item.Watcher.Host, status.State, status.Reason, status.Since, status.NextTry,
                item.Watcher.LineCount, item.Watcher.LastLine, item.Matcher.GetRules(), item.Matcher.GetSuspended());
        }).ToList();
        List<RuleState> rules = configStore.Config.Projects.SelectMany(project => project.LogAlerts.Select(rule => new RuleState(project.Id, rule.Name, store.FindMute(project.Id, rule.Name, now),
            store.FindLast(project.Id, rule.Name, _ => true)?.Time,
            store.FindLast(project.Id, rule.Name, match => match.Outcome is EMatchOutcome.Alerted or EMatchOutcome.Summary)?.Time,
            store.GetMatches(project.Id, rule.Name).Count))).ToList();
        return new AlertOverview(store.Paused, watcher.IsOff, logs, rules);
    }

    /// <summary>The lines that matched, the newest first.</summary>
    [HttpGet("matches")]
    public IReadOnlyList<AlertMatch> GetMatches(string project, string rule) => store.GetMatches(project, rule);

    [HttpPut("paused")]
    public AlertOverview SetPaused(PauseRequest request)
    {
        store.Paused = request.Paused;
        return Get();
    }

    [HttpPut("mute")]
    public AlertOverview SetMute(MuteRuleRequest request)
    {
        if (configStore.Config.FindProject(request.Project)?.LogAlerts.Any(rule => rule.Name == request.Rule) != true)
        {
            throw ApiException.NotFound($"There is no log alert \"{request.Rule}\" in this project.");
        }

        if (request.Minutes is <= 0 or > 60 * 24 * 366)
        {
            throw ApiException.BadRequest("Mute for at least a minute, and for a year at most.");
        }

        store.SetMute(request.Project, request.Rule, !request.Muted ? null
            : new AlertStore.RuleMute(request.Minutes is { } minutes ? time.GetUtcNow().UtcDateTime.AddMinutes(minutes) : null));
        return Get();
    }

    /// <summary>Does not wait for the next try of what is not connected.</summary>
    [HttpPost("retry")]
    public AlertOverview Retry()
    {
        watcher.TryNow();
        return Get();
    }

    /// <summary>For the form. Nothing is saved or sent. A POST because it may read a log on a host.</summary>
    [HttpPost("try")]
    public Task<TriedRule> Try(TryRuleRequest request, CancellationToken cancellationToken) => tester.TryAsync(request, cancellationToken);
}
