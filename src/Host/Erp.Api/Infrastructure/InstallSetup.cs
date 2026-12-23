using Erp.Database;
using Erp.Security.Infrastructure;
using Microsoft.Data.SqlClient;

namespace Erp.Api.Infrastructure;

/// <summary>
/// حالت نصب و به‌روزرسانی (Erp.Api.exe --setup): نصب‌کننده بعد از نوشتن appsettings.Production.json آن را اجرا می‌کند.
/// <list type="number">
/// <item>دیتابیس مرکزی و دیتابیس همه شرکت‌های تنظیمات ساخته (Persian_100_CI_AI) یا با اسکریپت‌های تازه به‌روز می‌شود.</item>
/// <item>کاتالوگ شرکت‌ها و کاربر admin ساخته می‌شود؛ رمز از Security:InitialAdminPassword (نصب‌کننده: متغیر محیطی) یا --admin-password،
/// و تا وقتی کسی وارد نشده با اجرای دوباره عوض می‌شود (نصب نیمه‌کاره).</item>
/// <item>هویت سرویس (--grant، مثلاً «IIS APPPOOL\Erp») در SQL Server لاگین و در هر دیتابیس db_owner می‌شود.</item>
/// </list>
/// با کاربری اجرا می‌شود که روی نمونه SQL Server مدیر است (نصب‌کننده با دسترسی Administrator؛ SQL با BUILTIN\Administrators).
/// </summary>
public static class InstallSetup
{
    public static bool IsRequested(string[] args) => args.Contains("--setup", StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        var log = app.Logger;
        Console.OutputEncoding = new System.Text.UTF8Encoding(false); // متن فارسی در install-log.txt
        string? Arg(string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        try
        {
            var companies = app.Configuration.GetSection("Companies").GetChildren()
                .Where(c => !string.IsNullOrWhiteSpace(c.Value)).ToDictionary(c => c.Key, c => c.Value!);
            if (companies.Count == 0) throw new InvalidOperationException("در تنظیمات (بخش Companies) هیچ شرکتی نیست.");

            var password = Arg("--admin-password") ?? app.Configuration["Security:InitialAdminPassword"];
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var bootstrapper = scope.ServiceProvider.GetRequiredService<SecurityBootstrapper>();
                await bootstrapper.InitializeAsync(companies, password ?? "admin");
                if (!string.IsNullOrEmpty(password) && await bootstrapper.RetryUnusedInstallAsync(companies, password))
                    Console.WriteLine("رمز اولیه admin تنظیم شد (هنوز کسی وارد برنامه نشده است).");
            }
            Console.WriteLine("دیتابیس مرکزی آماده است.");

            var migrator = app.Services.GetRequiredService<DatabaseMigrator>();
            foreach (var (key, connectionString) in companies)
            {
                var result = await migrator.MigrateAsync(connectionString);
                Console.WriteLine($"دیتابیس شرکت {key}: {(result.DatabaseCreated ? "ساخته شد" : "موجود بود")}؛ " +
                                  $"اسکریپت‌های اجراشده: {(result.AppliedScripts.Count == 0 ? "هیچ (به‌روز است)" : string.Join("، ", result.AppliedScripts))}");
            }

            if (Arg("--grant") is { Length: > 0 } identity)
            {
                var central = app.Configuration.GetConnectionString("Central")
                              ?? throw new InvalidOperationException("رشته اتصال Central در تنظیمات نیست.");
                foreach (var cs in companies.Values.Prepend(central))
                    await GrantAsync(cs, identity);
                Console.WriteLine($"دسترسی «{identity}» به دیتابیس‌ها داده شد.");
            }

            if (int.TryParse(Arg("--sql-max-memory-mb"), out var maxMb) && maxMb >= 512)
            {
                await ConfigureMemoryAsync(companies.Values.First(), maxMb);
                Console.WriteLine($"حافظه SQL Server: حداقل {Math.Min(1024, maxMb / 2)} و حداکثر {maxMb} مگابایت.");
            }
            Console.WriteLine("نصب دیتابیس با موفقیت تمام شد.");
            return 0;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "نصب دیتابیس ناموفق بود");
            Console.Error.WriteLine("خطا در نصب دیتابیس: " + ex.Message);
            return 1;
        }
    }

    /// <summary>لاگین ویندوزی برای هویت سرویس و عضویت db_owner در دیتابیس (اگر از قبل نباشد).</summary>
    private static async Task GrantAsync(string connectionString, string identity)
    {
        var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        var name = identity.Replace("]", "]]");
        var sql = $"""
            IF SUSER_ID(N'{identity.Replace("'", "''")}') IS NULL CREATE LOGIN [{name}] FROM WINDOWS;
            USE [{database.Replace("]", "]]")}];
            IF DATABASE_PRINCIPAL_ID(N'{identity.Replace("'", "''")}') IS NULL CREATE USER [{name}] FOR LOGIN [{name}];
            ALTER ROLE db_owner ADD MEMBER [{name}];
            """;
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>حافظه نمونه SQL Server (بدون حداقل، زیر فشار RAM حافظه کوئری به چند مگابایت می‌رسد و گزارش‌ها کند می‌شوند).</summary>
    private static async Task ConfigureMemoryAsync(string connectionString, int maxMb)
    {
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = new SqlCommand($"""
            EXEC sp_configure 'show advanced options', 1; RECONFIGURE;
            EXEC sp_configure 'min server memory (MB)', {Math.Min(1024, maxMb / 2)}; EXEC sp_configure 'max server memory (MB)', {maxMb}; RECONFIGURE;
            """, connection);
        await command.ExecuteNonQueryAsync();
    }
}
