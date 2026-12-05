using System.Globalization;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Limits;

/// <summary>
/// The operator's alert that a route's daily ceiling reached a threshold (ADR-ARCH-062): a fixed French
/// subject and text built from the route, the day and the threshold alone, values fixed for the alert,
/// so that every send of one alert to one recipient from one sender carries byte-identical content.
/// </summary>
/// <param name="Subject">The e-mail's subject.</param>
/// <param name="Text">The e-mail's plain text.</param>
/// <param name="IdempotencyScope">
/// <c>ceiling-alert/&lt;route&gt;/&lt;yyyy-MM-dd&gt;/&lt;50|100&gt;</c>, to which the e-mail adapter appends the
/// digest of the payload it sends (<see cref="Delivery.ResendEmail"/>).
/// </param>
internal sealed record CeilingAlert(string Subject, string Text, string IdempotencyScope)
{
    /// <summary>The alert of <paramref name="route"/>'s ceiling reaching <paramref name="threshold"/> % on <paramref name="day"/>.</summary>
    public static CeilingAlert Of(ContactKind route, DateOnly day, int threshold)
    {
        var by = route switch
        {
            ContactKind.Phone => "par SMS",
            ContactKind.Email => "par e-mail",
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, null),
        };
        var date = DayText(day);
        var percent = threshold.ToString(CultureInfo.InvariantCulture);

        return new CeilingAlert(
            $"Plafond quotidien des codes {by} : {percent} % atteint le {date}",
            $"Les demandes de code {by} ont atteint {percent} % du plafond quotidien le {date} (UTC).\n\n"
            + $"Au-delà du plafond, les demandes de code {by} sont refusées jusqu'à minuit UTC. "
            + "Le plafond est un réglage de l'hôte d'identité.",
            $"ceiling-alert/{CodeRouteConverter.ToToken(route)}/{date}/{percent}");
    }

    /// <summary><paramref name="day"/> as <c>yyyy-MM-dd</c>.</summary>
    public static string DayText(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
