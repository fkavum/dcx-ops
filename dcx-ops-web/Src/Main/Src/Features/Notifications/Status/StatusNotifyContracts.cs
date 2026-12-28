using Main.Core.Config;
using Main.Features.Status;

namespace Main.Features.Notifications.Status;

// Twin: dcx-ops-client/src/features/status/notify.ts

/// <summary>An item of the status pages that can send messages, with what its place in the config says about it.</summary>
/// <param name="Id">As <see cref="StatusItem.Id"/>.</param>
/// <param name="Notify">As stored; null: off.</param>
/// <param name="CertificateNotify">As stored; null: as <paramref name="Notify"/>.</param>
/// <param name="HasCertificate">An endpoint over https.</param>
/// <param name="IsProduction">An endpoint of an environment of the kind production.</param>
public sealed record StatusNotifyItem(string Id, NotifyConfig? Notify, NotifyConfig? CertificateNotify, bool HasCertificate, bool IsProduction)
{
    /// <summary>Since when it is down, when that was told or shown as muted. Null: nothing was.</summary>
    public DateTime? DownSince { get; init; }

    /// <summary>It has not worked since the app knows it, so there is nothing to tell before it has worked once.</summary>
    public bool NeverWorked { get; init; }
}

/// <param name="OfflineSince">This PC has no network: what fails elsewhere is not counted. Null: it has.</param>
public sealed record StatusNotifyState(DateTime? OfflineSince, IReadOnlyList<StatusNotifyItem> Items);

public enum ENotifyPart
{
    /// <summary>Down, reminders, and back again.</summary>
    Status,

    /// <summary>The end of its certificate.</summary>
    Certificate,
}

/// <param name="Enabled">Set: only switches, and the chosen channels stay. For many items at once.</param>
/// <param name="Notify">Without <paramref name="Enabled"/>: what is stored. Null removes it.</param>
public sealed record StatusNotifyRequest(IReadOnlyList<string> Ids, bool? Enabled = null, NotifyConfig? Notify = null, ENotifyPart Part = ENotifyPart.Status);
