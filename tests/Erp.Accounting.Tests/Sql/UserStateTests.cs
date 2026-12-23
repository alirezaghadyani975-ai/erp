using Erp.BaseData.Application.Users;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>ترجیح‌ها و پیش‌نویس خودکار فرم‌ها (base.UserStates).</summary>
[Collection(SqlCollection.Name)]
public class UserStateTests(SqlFixture db)
{
    [Fact]
    public async Task Draft_is_saved_overwritten_listed_and_deleted_for_the_current_user_only()
    {
        if (!db.Enabled) return;
        Task Save(string key, string json) => db.Run<UserStateService>(s => s.SaveAsync(UserStateKind.Draft, key, "فاکتور فروش جدید", json, default));
        Task<UserStateDto?> Get(UserStateKind kind, string key) => db.Run<UserStateService, UserStateDto?>(s => s.GetAsync(kind, key, default));

        await Save("sales/new", """{"_date":"1405/10/02"}""");
        await Save("sales/new", """{"_date":"1405/10/03"}""");
        Assert.Contains("1405/10/03", (await Get(UserStateKind.Draft, "sales/new"))!.Payload);
        Assert.Null(await Get(UserStateKind.Preference, "sales/new"));
        Assert.Equal("فاکتور فروش جدید", Assert.Single(await db.Run<UserStateService, List<UserStateDto>>(s => s.DraftsAsync(default))).Title);

        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        async Task<int> Sql(string sql) { await using var cmd = new SqlCommand(sql, c); return Convert.ToInt32(await cmd.ExecuteScalarAsync()); }
        // پیش‌نویس کاربر دیگر دیده نمی‌شود؛ پیش‌نویس کهنه خود کاربر پاک می‌شود؛ هیچ‌کدام در لاگ تغییرات نیست
        await Sql("""
            INSERT base.UserStates (UserId, Kind, StateKey, Title, Payload, UpdatedAt) VALUES (999, 2, 'sales/new', N'دیگری', '{}', SYSUTCDATETIME());
            INSERT base.UserStates (UserId, Kind, StateKey, Title, Payload, UpdatedAt)
            SELECT UserId, 2, 'vouchers/new', N'کهنه', '{}', DATEADD(DAY, -31, SYSUTCDATETIME()) FROM base.UserStates WHERE StateKey = 'sales/new' AND UserId <> 999;
            SELECT 0
            """);
        Assert.Equal("sales/new", Assert.Single(await db.Run<UserStateService, List<UserStateDto>>(s => s.DraftsAsync(default))).StateKey);
        await db.Run<UserStateService>(s => s.DeleteAsync(UserStateKind.Draft, "sales/new", default));
        Assert.Null(await Get(UserStateKind.Draft, "sales/new"));
        Assert.Equal(1, await Sql("SELECT COUNT(*) FROM base.UserStates WHERE UserId = 999"));
        Assert.Equal(0, await Sql("SELECT COUNT(*) FROM audit.ChangeLog WHERE EntityName = 'UserState'"));
        await Sql("DELETE base.UserStates; SELECT 0");
    }
}
