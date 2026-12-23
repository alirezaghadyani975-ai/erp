using Erp.SharedKernel.Reminders;

namespace Erp.Api.Infrastructure;

public sealed record ReminderList(List<ReminderKind> Kinds, List<Reminder> Items);

/// <summary>یادآوری‌های همه ماژول‌ها برای کاربر جاری (<see cref="IReminderSource"/>). خطای یک ماژول بقیه را از کار نمی‌اندازد.</summary>
public sealed class ReminderService(IEnumerable<IReminderSource> sources, ILogger<ReminderService> logger)
{
    public async Task<ReminderList> GetAsync(CancellationToken ct)
    {
        var (kinds, items) = (new List<ReminderKind>(), new List<Reminder>());
        foreach (var source in sources)
        {
            kinds.AddRange(source.Kinds);
            try { items.AddRange(await source.GetAsync(ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "خواندن یادآوری‌های {Source} ممکن نشد.", source.GetType().Name);
            }
        }
        return new ReminderList(kinds, items.OrderByDescending(i => i.Overdue).ToList());
    }
}
