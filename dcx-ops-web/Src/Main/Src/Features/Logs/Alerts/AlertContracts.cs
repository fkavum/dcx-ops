using System.Text.Json.Nodes;

namespace Main.Features.Logs.Alerts;

// Twin: dcx-ops-client/src/features/logs/alerts/api.ts

/// <param name="Rules">Names of the rules about it.</param>
/// <param name="Suspended">Those of them that are not used here any more: their expression takes too long for these lines.</param>
/// <param name="Host">Null: this PC.</param>
/// <param name="Lines">Read since it began.</param>
public sealed record WatchedLog(
    string Project, string Service, string Environment, string Source, string? Host, EWatchState State, string? Reason, DateTime Since, DateTime? NextTry, long Lines, DateTime? LastLine,
    IReadOnlyList<string> Rules, IReadOnlyList<string> Suspended);

/// <param name="Muted">Null: not. Its own mute; that of the project and of everything is the notifications' business.</param>
/// <param name="LastMatch">Whatever came of it.</param>
/// <param name="LastAlert">The last one that led to a message.</param>
public sealed record RuleState(string Project, string Rule, AlertStore.RuleMute? Muted, DateTime? LastMatch, DateTime? LastAlert, int Matches);

/// <param name="IsOff">Nothing runs by itself in this instance.</param>
public sealed record AlertOverview(bool Paused, bool IsOff, IReadOnlyList<WatchedLog> Logs, IReadOnlyList<RuleState> Rules);

public sealed record PauseRequest(bool Paused);

/// <param name="Minutes">Null: until it is ended.</param>
public sealed record MuteRuleRequest(string Project, string Rule, bool Muted, int? Minutes = null);

/// <summary>A rule as in a form, tried on lines. Nothing is saved or sent.</summary>
/// <param name="Rule">The fields of a LogAlertConfig; the name does not matter.</param>
/// <param name="Lines">Pasted ones. Null: the last ones of a log.</param>
public sealed record TryRuleRequest(string Project, JsonObject Rule, IReadOnlyList<string>? Lines, string? Service, string? Environment, string? Source, int Last = 500);

/// <param name="Start">Of what was found in it.</param>
public sealed record TriedLine(string Text, bool Matches, bool Ignored, int Start, int Length);

/// <param name="Alerts">Messages there would have been. Null: the lines have no times, so it cannot be told for a rule that counts.</param>
/// <param name="Problem">The log cannot be read.</param>
public sealed record TriedRule(string? Problem, IReadOnlyList<TriedLine> Lines, int Matches, int Ignored, int? Alerts, string Verdict);
