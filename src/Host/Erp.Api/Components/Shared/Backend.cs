using Erp.Api.Infrastructure;
using Erp.Database;
using Erp.Security.Application;
using Erp.Security.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Security;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Erp.Api.Components.Shared;

/// <summary>
/// اجرای هر عملیات رابط کاربری در یک scope جدید DI.
/// در Blazor Server یک scope برای کل اتصال کاربر باقی می‌ماند؛ اگر DbContext در آن بماند،
/// خطای یک عملیات روی عملیات بعدی اثر می‌گذارد. با scope جدا، هر عملیات DbContext تمیز خودش را دارد.
/// نشست کاربر (کاربر، شرکت، مجوزها) از اتصال به scope عملیات کپی می‌شود.
/// </summary>
public sealed class Backend(IServiceScopeFactory scopes, AppSession session, NavigationManager nav, ILogger<Backend> logger, IConfiguration config, IDialogService dialogs)
{
    /// <summary>عملیات کندتر از این (میلی‌ثانیه) در لاگ هشدار می‌گیرد؛ تنظیم: Diagnostics:SlowOperationMs.</summary>
    private int SlowMs => config.GetValue("Diagnostics:SlowOperationMs", 700);

    /// <param name="expected">نسخه‌ای که فرم موقع باز شدن دیده (<see cref="VersionAsync"/>)؛ اگر از آن به بعد کس دیگری رکورد را تغییر داده باشد، ذخیره نمی‌شود.</param>
    public async Task<Result<T>> Run<TService, T>(Func<TService, Task<T>> operation, RecordVersion? expected = null) where TService : notnull
    {
        // سرویس هشداری دارد که کاربر باید تأیید کند (ConfirmationRequiredException): پرسیده و همان عملیات از اول اجرا می‌شود
        var accepted = new List<string>();
        while (true)
        {
            var (result, question) = await RunOnceAsync(operation, expected, accepted);
            if (question is null) return result;
            if (!await dialogs.AskAsync("نیاز به تأیید", question.Message, "بله، ثبت شود", "برگشت")) return Result<T>.Fail("ثبت نشد.");
            accepted.Add(question.Key);
        }
    }

    private async Task<(Result<T> Result, ConfirmationRequiredException? Question)> RunOnceAsync<TService, T>(Func<TService, Task<T>> operation,
        RecordVersion? expected, List<string> accepted) where TService : notnull
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan sessionTime = default;
        try
        {
            await session.EnsureAsync();
            sessionTime = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<AppSession>().Adopt(session);
            var confirmations = scope.ServiceProvider.GetRequiredService<Confirmations>();
            confirmations.Interactive = true;
            accepted.ForEach(confirmations.Accept);
            if (expected is not null) scope.ServiceProvider.GetRequiredService<RecordVersions>().Expect(expected);
            return (Result<T>.Ok(await operation(scope.ServiceProvider.GetRequiredService<TService>())), null);
        }
        catch (ConfirmationRequiredException ex)
        {
            return (default, ex);
        }
        catch (SessionExpiredException ex)
        {
            nav.NavigateTo($"{Auth.LoginPath}?expired=1", forceLoad: true);
            return (Result<T>.Fail(ex.Message), null);
        }
        catch (ForbiddenException ex)
        {
            await LogDeniedAsync(ex.Message);
            return (Result<T>.Fail(ex.Message), null);
        }
        catch (Exception ex) when (IsCancellation(ex))
        {
            // لغو عمدی (مثلاً جستجوی قبلی انتخاب‌گر با تایپ حرف بعدی)؛ خطا نیست و لاگ نمی‌شود.
            // SqlClient لغو را گاهی با SqlException «Operation cancelled by user» می‌دهد، نه OperationCanceledException.
            return (Result<T>.Fail("عملیات لغو شد."), null);
        }
        catch (Exception ex)
        {
            var message = ErrorMessages.ForUser(ex);
            if (message is null)
            {
                var code = ErrorCode.New();
                logger.LogError(ex, "خطای پیش‌بینی‌نشده {Code} در رابط کاربری ({Service}، کاربر: {User})", code,
                    typeof(TService).Name, session.UserName);
                message = ErrorCode.Message(code);
            }
            return (Result<T>.Fail(message), null);
        }
        finally
        {
            // عملیات کند در لاگ (برای پیدا کردن گلوگاه روی داده‌های سنگین)
            var total = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (total.TotalMilliseconds >= SlowMs)
                logger.LogWarning("عملیات کند {Service}: {Total} میلی‌ثانیه (نشست {Session})", typeof(TService).Name,
                    (int)total.TotalMilliseconds, (int)sessionTime.TotalMilliseconds);
        }
    }

    private static bool IsCancellation(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is OperationCanceledException
                || (e.GetType().Name == "SqlException" && e.Message.Contains("Operation cancelled by user", StringComparison.Ordinal)))
                return true;
        return false;
    }

    public Task<Result<bool>> Run<TService>(Func<TService, Task> operation, RecordVersion? expected = null) where TService : notnull =>
        Run<TService, bool>(async s => { await operation(s); return true; }, expected);

    /// <summary>نسخه فعلی رکورد برای کنترل هنگام ذخیره؛ پیش از خواندن خود فرم گرفته شود. نام = موجودیت در لاگ تغییرات.</summary>
    public async Task<RecordVersion?> VersionAsync(string entity, long id) =>
        (await Run<RecordVersions, RecordVersion>(v => v.ReadAsync(entity, id, default))).Value;

    /// <summary>از وقتی فرم باز شده کس دیگری رکورد را تغییر داده است؟ (تب‌ها ساعت‌ها باز می‌مانند؛ پیش از شروع اصلاح پرسیده می‌شود.)</summary>
    public async Task<bool> IsStaleAsync(RecordVersion? version) =>
        version is not null && (await Run<RecordVersions, bool>(v => v.IsStaleAsync(version, default))).Value;

    /// <summary>ثبت تلاش بدون مجوز در لاگ امنیتی (اگر ثبت نشد، کار کاربر متوقف نمی‌شود).</summary>
    private async Task LogDeniedAsync(string message)
    {
        if (!session.IsAuthenticated) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuthService>().LogAsync(SecurityEvent.AccessDenied, session.UserId,
                session.UserName, session.Info?.CompanyKey, session.Ip, message, default);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "ثبت تلاش بدون مجوز در لاگ امنیتی نشد.");
        }
    }
}

public readonly record struct Result<T>(bool Success, T? Value, string? Error)
{
    public static Result<T> Ok(T value) => new(true, value, null);
    public static Result<T> Fail(string error) => new(false, default, error);
}
