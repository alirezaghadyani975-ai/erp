using System.Globalization;
using System.Text.Json;
using Erp.Database;
using Erp.Security.Application;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.Data.SqlClient;

namespace Erp.Api.Infrastructure;

public sealed record AuditChange(string Field, string FieldTitle, string? Old, string? New);

public sealed record AuditEntryDto(long Id, string At, string Entity, string EntityTitle, long EntityId, char Action,
    string ActionTitle, string? UserName, string? Ip, Guid? OperationId, string? ParentEntity, long? ParentId,
    List<AuditChange> Changes);

/// <param name="Entity">نام موجودیت (مثل Payment)؛ ردیف‌های آن هم می‌آیند.</param>
public sealed record AuditFilter(string? FromDate = null, string? ToDate = null, string? UserName = null, string? Entity = null,
    char? Action = null, string? Term = null, int Take = 300);

/// <summary>
/// خواندن لاگ تغییرات (audit.ChangeLog) دیتابیس شرکت جاری: تاریخچه یک فرم (با ردیف‌هایش) و گزارش کامل با فیلتر.
/// </summary>
public sealed class AuditLogService(CompanyConnection connection, IAccessControl access, IRecordAccess records)
{
    private const string Columns =
        "Id, [At], EntityName, EntityId, [Action], OldValue, NewValue, UserName, Ip, OperationId, ParentEntity, ParentId";

    /// <summary>تاریخچه یک فرم یا تعریف: خودش و ردیف‌ها/زیرمجموعه‌هایش، جدیدترین اول.</summary>
    public async Task<List<AuditEntryDto>> HistoryAsync(string entity, long id, CancellationToken ct)
    {
        access.Demand(SecurityPermissions.AuditHistory);
        await DemandCanSeeAsync(entity, id, ct);
        var sql = $"""
            SELECT TOP (2000) {Columns} FROM audit.ChangeLog
            WHERE (EntityName = @e AND EntityId = @id) OR (ParentEntity = @e AND ParentId = @id)
            ORDER BY Id DESC
            """;
        return await QueryAsync(sql, [new SqlParameter("@e", entity), new SqlParameter("@id", id)], ct);
    }

    /// <summary>
    /// تاریخچه فقط برای فرمی که کاربر اجازه دیدن خودش را دارد: خود فرم از سرویسش خوانده می‌شود تا مجوز مشاهده،
    /// محدوده داده (صندوق/بانک/تنخواه/سال مالی) و «فقط اسناد خودش» همان‌جا کنترل شود. اگر فرم حذف شده باشد،
    /// تاریخچه‌اش را فقط کاربر بدون محدودیت داده می‌بیند.
    /// </summary>
    private async Task DemandCanSeeAsync(string entity, long id, CancellationToken ct)
    {
        if (access.IsSystemAdmin) return;
        try
        {
            await records.DemandAsync(entity, id, RecordAction.View, ct);
        }
        catch (Erp.SharedKernel.Domain.NotFoundException)
        {
            var limited = access.OwnDocsOnly || Enum.GetValues<ScopeKind>().Any(k => access.Allowed(k) is not null);
            if (limited) throw new ForbiddenException("این فرم حذف شده است و تاریخچه‌اش فقط برای کاربر بدون محدودیت داده نمایش داده می‌شود.");
        }
    }

    public async Task<List<AuditEntryDto>> SearchAsync(AuditFilter f, CancellationToken ct)
    {
        access.Demand(SecurityPermissions.AuditReport);
        var where = new List<string>();
        var ps = new List<SqlParameter> { new("@take", Math.Clamp(f.Take, 1, 5000)) };
        if (PersianDate.TryParse(f.FromDate, out var from))
        {
            where.Add("[At] >= @from");
            ps.Add(new SqlParameter("@from", PersianDate.IranDayStartUtc(from)));
        }
        if (PersianDate.TryParse(f.ToDate, out var to))
        {
            where.Add("[At] < @to");
            ps.Add(new SqlParameter("@to", PersianDate.IranDayStartUtc(to.AddDays(1))));
        }
        if (PersianText.NormalizeOrNull(f.UserName) is { } user)
        {
            where.Add("UserName = @user");
            ps.Add(new SqlParameter("@user", user));
        }
        if (!string.IsNullOrWhiteSpace(f.Entity))
        {
            where.Add("(EntityName = @entity OR ParentEntity = @entity)");
            ps.Add(new SqlParameter("@entity", f.Entity));
        }
        if (f.Action is { } action)
        {
            where.Add("[Action] = @action");
            ps.Add(new SqlParameter("@action", action.ToString()));
        }
        if (PersianText.NormalizeOrNull(f.Term) is { } term)
        {
            where.Add("(OldValue LIKE @term OR NewValue LIKE @term)");
            ps.Add(new SqlParameter("@term", $"%{term.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]")}%"));
        }
        var sql = $"SELECT TOP (@take) {Columns} FROM audit.ChangeLog {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")} ORDER BY Id DESC";
        return await QueryAsync(sql, ps, ct);
    }

    /// <summary>کاربرانی که در لاگ این شرکت تغییر ثبت کرده‌اند (برای فیلتر).</summary>
    public async Task<List<string>> UsersAsync(CancellationToken ct)
    {
        access.Demand(SecurityPermissions.AuditReport);
        var result = new List<string>();
        await EnsureOpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT DISTINCT UserName FROM audit.ChangeLog WHERE UserName IS NOT NULL ORDER BY UserName",
            connection.Connection, (SqlTransaction?)connection.CurrentTransaction);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    private sealed record RawEntry(long Id, DateTime At, string Entity, long EntityId, char Action,
        Dictionary<string, JsonElement> Old, Dictionary<string, JsonElement> New, string? UserName, string? Ip,
        Guid? OperationId, string? ParentEntity, long? ParentId);

    private async Task<List<AuditEntryDto>> QueryAsync(string sql, IEnumerable<SqlParameter> parameters, CancellationToken ct)
    {
        await EnsureOpenAsync(ct);
        var raw = new List<RawEntry>();
        await using (var cmd = new SqlCommand(sql, connection.Connection, (SqlTransaction?)connection.CurrentTransaction))
        {
            cmd.Parameters.AddRange(parameters.ToArray());
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                raw.Add(new RawEntry(reader.GetInt64(0), reader.GetDateTime(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4)[0],
                    Parse(reader.IsDBNull(5) ? null : reader.GetString(5)), Parse(reader.IsDBNull(6) ? null : reader.GetString(6)),
                    reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetInt64(11)));
        }

        raw = DropRewrittenRows(raw);
        var names = await ResolveNamesAsync(raw, ct);
        return raw.Select(r => new AuditEntryDto(r.Id,
            PersianDate.ToPersianDateTime(r.At) + ":" + PersianDate.ToIranTime(r.At).ToString("ss"),
            r.Entity, AuditLabels.Entity(r.Entity), r.EntityId, r.Action, AuditLabels.Action(r.Action), r.UserName, r.Ip,
            r.OperationId, r.ParentEntity, r.ParentId, Changes(r, names))).ToList();
    }

    /// <summary>
    /// فرم‌ها هنگام اصلاح ردیف‌هایشان را حذف و دوباره درج می‌کنند؛ ردیفی که با همان مقادیر دوباره ساخته شده
    /// تغییر واقعی نیست و از نمایش حذف می‌شود (جفت حذف/ایجاد هم‌محتوا در یک عملیات).
    /// </summary>
    private static List<RawEntry> DropRewrittenRows(List<RawEntry> rows)
    {
        var drop = new HashSet<long>();
        foreach (var op in rows.Where(r => r.OperationId is not null).GroupBy(r => (r.OperationId, r.Entity)))
        {
            var deleted = op.Where(r => r.Action == 'D').ToList();
            foreach (var inserted in op.Where(r => r.Action == 'I'))
            {
                var signature = Signature(inserted.New, inserted);
                var match = deleted.FirstOrDefault(d => !drop.Contains(d.Id) && Signature(d.Old, d) == signature);
                if (match is null) continue;
                drop.Add(match.Id);
                drop.Add(inserted.Id);
            }
        }
        return drop.Count == 0 ? rows : rows.Where(r => !drop.Contains(r.Id)).ToList();
    }

    private static string Signature(Dictionary<string, JsonElement> values, RawEntry e) =>
        string.Join("|", values.Where(kv => kv.Value.ValueKind != JsonValueKind.Null && !IsTechnical(kv.Key, e)
                                            && kv.Key != "CreatedAt" && kv.Key != "UpdatedAt")
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value.GetRawText()}"));

    /// <summary>فیلدهای فنی که به کاربر نشان داده نمی‌شوند: شناسه، کلید والد و شناسه ردیف‌ها.</summary>
    private static bool IsTechnical(string field, RawEntry e) =>
        (e.Entity == "Attachment" && field is "EntityName" or "EntityId" or "UploadedBy" or "UploadedAt")
        || field == "Id" || field.EndsWith("LineId", StringComparison.Ordinal) || field is "SourceEntityId" or "OperationId"
            or "InvoiceId" or "PaymentId" or "ReceiptId" or "SettlementId"
        || (e.ParentEntity is not null && field == e.ParentEntity + "Id")
        || (e.Entity == "FormRecordValue" && field == "RowNo" && (e.Action == 'D' ? e.Old : e.New).TryGetValue(field, out var row) && row.ValueKind == JsonValueKind.Number && row.GetInt32() == 0)
        || (e.Entity == "FormRecordValue" && field is "RecordId" or "TableKey" or "FieldKey" or "RefKind" or "RefId") || (e.Entity is "FormRecord" or "CustomFormVersion" && field == "FormId");

    // عنوانی که در خود جدول نیست: آخرین عنوان واحد و پست، نام شخصِ پرونده
    private const string OrgUnits = "(SELECT u.Id, u.Code + N' - ' + s.Title AS Title FROM hr.OrgUnits u CROSS APPLY (SELECT TOP 1 Title FROM hr.OrgUnitStates WHERE OrgUnitId = u.Id ORDER BY FromDate DESC) s) x",
        OrgPositions = "(SELECT p.Id, p.Code + N' - ' + s.Title AS Title FROM hr.Positions p CROSS APPLY (SELECT TOP 1 Title FROM hr.PositionStates WHERE PositionId = p.Id ORDER BY FromDate DESC) s) x",
        Employees = "(SELECT e.Id, p.DisplayName AS Title FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId) x";

    /// <summary>جدول عنوان هر فیلد شناسه‌ای (برای نمایش «صندوق مرکزی» به‌جای عدد ۳).</summary>
    private static readonly Dictionary<string, (string Table, string Title)> Lookups = new()
    {
        ["PersonId"] = ("base.Persons", "DisplayName"),
        ["SupplierId"] = ("base.Persons", "DisplayName"),
        ["HolderPersonId"] = ("base.Persons", "DisplayName"),
        ["CashBoxId"] = ("trs.CashBoxes", "Title"),
        ["BankAccountId"] = ("trs.BankAccounts", "Title"),
        ["ImprestFundId"] = ("trs.ImprestFunds", "Title"),
        ["AccountId"] = ("fin.Accounts", "Code + N' - ' + Title"),
        ["CounterAccountId"] = ("fin.Accounts", "Code + N' - ' + Title"),
        ["CostFactorId"] = ("cost.CostFactors", "Title"),
        ["CostCenterId"] = ("cost.CostCenters", "Title"),
        ["BankId"] = ("base.Banks", "Title"),
        ["FiscalYearId"] = ("fin.FiscalYears", "Title"),
        ["DetailTypeId"] = ("fin.DetailTypes", "Title"),
        ["Detail1Id"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["Detail2Id"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["Detail3Id"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["Detail4Id"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["Detail5Id"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["Detail6Id"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["LeafId"] = ("trs.InstrumentLeaves", "SerialNo"),
        ["TypeId"] = ("trs.TransactionTypes", "Title"),
        ["ManagerPersonId"] = ("base.Persons", "DisplayName"),
        ["CenterId"] = ("cost.CostCenters", "Title"),
        ["TargetCenterId"] = ("cost.CostCenters", "Title"),
        ["FromBankAccountId"] = ("trs.BankAccounts", "Title"),
        ["FromCashBoxId"] = ("trs.CashBoxes", "Title"),
        ["OrgUnitId"] = (OrgUnits, "Title"),
        ["ParentUnitId"] = (OrgUnits, "Title"),
        ["PositionId"] = (OrgPositions, "Title"),
        ["ParentPositionId"] = (OrgPositions, "Title"),
        ["EmployeeId"] = (Employees, "Title"),
        ["SubstituteId"] = (Employees, "Title"),
        ["JobId"] = ("hr.Jobs", "Title"),
        ["UnitTypeId"] = ("base.LookupItems", "Title"),
        ["RankId"] = ("base.LookupItems", "Title"),
        ["BudgetId"] = ("fin.Budgets", "Title"),
        ["BudgetLine.CenterId"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["BudgetLine.FactorId"] = ("fin.DetailAccounts", "Code + N' - ' + Title"),
        ["BudgetLineId"] = ("(SELECT l.Id, CONCAT_WS(N'، ', a.Code + N' ' + a.Title, c.Title, f.Title) AS Title FROM fin.BudgetLines l LEFT JOIN fin.Accounts a ON a.Id = l.AccountId LEFT JOIN fin.DetailAccounts c ON c.Id = l.CenterId LEFT JOIN fin.DetailAccounts f ON f.Id = l.FactorId) x", "Title"),
        ["ProductId"] = ("inv.Items", "Code + N' - ' + Title"),
        ["BomId"] = ("prd.Boms", "Code + N' - ' + Title"),
        ["OutputWarehouseId"] = ("inv.Warehouses", "Title"),
    };

    /// <summary>نوع (TypeId) فقط در فرم‌های خزانه نوع دریافت/پرداخت است.</summary>
    private static bool UsesLookup(string field, string entity) =>
        LookupOf(field, entity) is not null && (field != "TypeId" || entity is "Receipt" or "Payment" or "ImprestSettlementLine");

    /// <summary>«موجودیت.فیلد» بر «فیلد» مقدم است (مرکز هزینه در بودجه حساب تفصیلی است، نه خود مرکز).</summary>
    private static (string Table, string Title)? LookupOf(string field, string entity) =>
        Lookups.TryGetValue($"{entity}.{field}", out var own) ? own : Lookups.TryGetValue(field, out var any) ? any : null;

    private async Task<Dictionary<(string Table, long Id), string>> ResolveNamesAsync(List<RawEntry> rows, CancellationToken ct)
    {
        var wanted = new Dictionary<string, HashSet<long>>();
        foreach (var r in rows)
            foreach (var (field, value) in r.Old.Concat(r.New))
                if (UsesLookup(field, r.Entity) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id))
                {
                    var (table, _) = LookupOf(field, r.Entity)!.Value;
                    if (!wanted.TryGetValue(table, out var set)) wanted[table] = set = [];
                    set.Add(id);
                }

        var result = new Dictionary<(string, long), string>();
        foreach (var (table, ids) in wanted)
        {
            var title = Lookups.Values.First(l => l.Table == table).Title;
            foreach (var chunk in ids.Chunk(500))
            {
                // جدول و ستون از فهرست ثابت بالا می‌آیند (نه ورودی کاربر)؛ شناسه‌ها عددی‌اند
                var sql = $"SELECT Id, {title} FROM {table} WHERE Id IN ({string.Join(",", chunk)})";
                try
                {
                    await using var cmd = new SqlCommand(sql, connection.Connection, (SqlTransaction?)connection.CurrentTransaction);
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                        if (!reader.IsDBNull(1)) result[(table, Convert.ToInt64(reader.GetValue(0)))] = reader.GetString(1);
                }
                catch (SqlException) { } // جدولی که در این شرکت نیست: عدد نمایش داده می‌شود
            }
        }
        return result;
    }

    private async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (connection.Connection.State != System.Data.ConnectionState.Open) await connection.Connection.OpenAsync(ct);
    }

    private static List<AuditChange> Changes(RawEntry e, Dictionary<(string Table, long Id), string> names)
    {
        string? Format(string field, JsonElement v)
        {
            if (UsesLookup(field, e.Entity) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var id))
                return names.TryGetValue((LookupOf(field, e.Entity)!.Value.Table, id), out var title) ? title : $"#{id} (حذف‌شده)";
            return AuditLabels.Value(field, v);
        }

        return e.Old.Keys.Union(e.New.Keys)
            .Where(k => !IsTechnical(k, e))
            .Select(k => new AuditChange(k, AuditLabels.Field(k),
                e.Old.TryGetValue(k, out var o) ? Format(k, o) : null,
                e.New.TryGetValue(k, out var n) ? Format(k, n) : null))
            .OrderBy(c => AuditLabels.Order(c.Field)).ToList();
    }

    private static Dictionary<string, JsonElement> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>عنوان فارسی موجودیت‌ها، فیلدها و قالب مقدارها برای نمایش لاگ تغییرات.</summary>
public static class AuditLabels
{
    private static readonly Dictionary<string, string> Entities = new()
    {
        ["Voucher"] = "سند حسابداری", ["VoucherLine"] = "ردیف سند", ["Account"] = "حساب", ["AccountDetailLevel"] = "سطح تفصیلی حساب",
        ["AccountDetailLevelType"] = "گروه مجاز سطح تفصیلی", ["AccountDetailLevelRole"] = "نقش مجاز سطح تفصیلی",
        ["DetailType"] = "گروه تفصیلی", ["DetailAccount"] = "حساب تفصیلی", ["FiscalYear"] = "سال مالی", ["FiscalPeriod"] = "دوره مالی",
        ["PostingTemplate"] = "الگوی صدور سند", ["PostingTemplateLine"] = "ردیف الگوی سند",
        ["Person"] = "شخص", ["PersonRole"] = "نقش شخص", ["PersonAddress"] = "نشانی شخص", ["PersonContact"] = "رابط شخص",
        ["PersonBankAccount"] = "حساب بانکی شخص", ["PersonAttachment"] = "پیوست شخص", ["Attachment"] = "پیوست", ["PersonRoleType"] = "نقش اشخاص",
        ["LookupItem"] = "قلم جدول پایه", ["Bank"] = "بانک", ["VatRate"] = "نرخ مالیات و عوارض", ["CompanyProfile"] = "مشخصات شرکت", ["WorkYear"] = "تقویم کاری", ["WorkYearDay"] = "روز تقویم",
        ["CostFactor"] = "عامل هزینه", ["CostCenter"] = "مرکز هزینه", ["CostCenterType"] = "نوع مرکز هزینه",
        ["CostCenterAllocation"] = "تسهیم مرکز هزینه",
        ["ExpenseInvoice"] = "شناسایی هزینه", ["ExpenseInvoiceLine"] = "ردیف شناسایی هزینه",
        ["CashBox"] = "صندوق", ["BankAccount"] = "حساب بانکی", ["ImprestFund"] = "تنخواه‌گردان", ["CashPlan"] = "دریافت یا پرداخت ثابت", ["CashDate"] = "تاریخ در پیش‌بینی نقدینگی", ["CashForecastSetting"] = "تنظیمات پیش‌بینی نقدینگی", ["TransactionType"] = "نوع دریافت/پرداخت",
        ["Receipt"] = "دریافت", ["ReceiptLine"] = "ردیف دریافت", ["ReceivedCheque"] = "چک دریافتی",
        ["Payment"] = "پرداخت", ["PaymentLine"] = "ردیف پرداخت", ["IssuedCheque"] = "چک صادره",
        ["Transfer"] = "انتقال وجه", ["ImprestSettlement"] = "صورت‌هزینه تنخواه", ["ImprestSettlementLine"] = "ردیف صورت‌هزینه",
        ["ChequeOperation"] = "عملیات چک", ["ChequeOperationLine"] = "ردیف عملیات چک", ["Guarantee"] = "سند تضمینی",
        ["InstrumentBook"] = "دسته‌چک/دفتر سفته", ["InstrumentLeaf"] = "برگ چک/سفته", ["BankGuarantee"] = "ضمانت‌نامه بانکی",
        ["InvoiceSettlement"] = "تسویه فاکتور", ["BankStatement"] = "صورتحساب بانک", ["BankStatementLine"] = "ردیف صورتحساب بانک", ["BankMatch"] = "تطبیق بانکی",
        ["SalesInvoice"] = "فاکتور فروش", ["SalesInvoiceLine"] = "ردیف فاکتور فروش", ["SalesReturn"] = "برگشت از فروش", ["SalesReturnLine"] = "ردیف برگشت از فروش",
        ["Quote"] = "پیش‌فاکتور", ["QuoteLine"] = "ردیف پیش‌فاکتور", ["SalesOrder"] = "سفارش فروش", ["SalesOrderLine"] = "ردیف سفارش فروش", ["PurchaseRequest"] = "درخواست خرید", ["PurchaseRequestLine"] = "ردیف درخواست خرید",
        ["PurchaseInquiry"] = "استعلام قیمت", ["InquiryLine"] = "ردیف استعلام", ["InquiryOffer"] = "پیشنهاد فروشنده", ["InquiryPrice"] = "قیمت پیشنهادی", ["PurchaseOrder"] = "سفارش خرید", ["PurchaseOrderLine"] = "ردیف سفارش خرید", ["ItemPack"] = "واحد فرعی کالا", ["MeasureUnit"] = "واحد سنجش", ["PriceList"] = "لیست قیمت", ["PriceListItem"] = "قیمت کالا در لیست", ["CustomerTerms"] = "اعتبار مشتری",
        ["ImportFile"] = "پرونده خرید خارجی", ["ImportLine"] = "کالای پرونده خارجی", ["ImportCost"] = "هزینه خرید خارجی", ["ImportCostType"] = "نوع هزینه خرید خارجی",
        ["Currency"] = "ارز", ["CurrencyRate"] = "نرخ ارز", ["Revaluation"] = "تسعیر ارز", ["RevaluationRate"] = "نرخ تسعیر",
        ["PurchaseInvoice"] = "فاکتور خرید", ["PurchaseInvoiceLine"] = "ردیف فاکتور خرید", ["PurchaseReturn"] = "برگشت از خرید", ["PurchaseReturnLine"] = "ردیف برگشت از خرید",
        ["Item"] = "کالا/خدمت", ["ItemGroup"] = "گروه کالا", ["ItemCategory"] = "نوع کالا", ["Warehouse"] = "انبار", ["Lot"] = "سری ساخت", ["StockLineLot"] = "سری ردیف انبار", ["StockDoc"] = "سند انبار", ["StockDocLine"] = "ردیف سند انبار",
        ["StockCount"] = "انبارگردانی", ["StockCountLine"] = "ردیف انبارگردانی", ["CostRun"] = "محاسبه بهای تمام‌شده", ["CostBalance"] = "مانده بهای کالا", ["CostAdjustment"] = "تعدیل بهای رسید",
        ["Asset"] = "دارایی ثابت", ["AssetGroup"] = "نوع دارایی", ["AssetDoc"] = "رویداد دارایی", ["SmallAssetLimit"] = "حد نصاب دارایی", ["DepreciationRun"] = "محاسبه استهلاک", ["DepreciationLine"] = "استهلاک دارایی",
        ["Bom"] = "فرمول ساخت", ["BomMaterial"] = "ماده فرمول ساخت", ["BomOperation"] = "عملیات فرمول ساخت", ["BomScrap"] = "ضایعات فرمول ساخت", ["BomSubstitute"] = "ماده جایگزین",
        ["Budget"] = "بودجه", ["BudgetLine"] = "ردیف بودجه", ["BudgetChange"] = "اصلاحیه بودجه", ["BudgetChangeLine"] = "ردیف اصلاحیه بودجه", ["WorkOrder"] = "دستور تولید", ["CenterCapacity"] = "ظرفیت مرکز تولید", ["ProductionReport"] = "گزارش تولید", ["ProductionMaterial"] = "مواد گزارش تولید", ["ProductionOperation"] = "عملیات گزارش تولید", ["ProductionOperator"] = "اپراتور گزارش تولید",
        ["ProductionScrap"] = "ضایعات گزارش تولید", ["ProductionStockDoc"] = "سند انبار گزارش تولید",
        ["Workshop"] = "کارگاه بیمه", ["Job"] = "شغل", ["Employee"] = "پرونده پرسنلی", ["OrgUnit"] = "واحد سازمانی", ["OrgUnitState"] = "وضعیت واحد", ["Position"] = "پست سازمانی", ["PositionState"] = "وضعیت پست",
        ["Assignment"] = "انتصاب", ["CustomForm"] = "طرح فرم", ["CustomFormVersion"] = "نسخه فرم", ["FormRecord"] = "فرم شرکت", ["FormRecordValue"] = "مقدار فرم", ["FormQuery"] = "پرس‌وجو", ["FormConnection"] = "وب‌سرویس", ["BusinessProcess"] = "طرح فرایند", ["CustomReport"] = "گزارش شرکت", ["Substitute"] = "جانشین", ["Decree"] = "حکم", ["DecreeItem"] = "قلم حکم", ["PayItem"] = "قلم حقوق", ["PaySettings"] = "تنظیمات حقوق",
        ["YearParam"] = "پارامتر سال حقوق", ["EmploymentGroup"] = "گروه استخدامی", ["GroupParam"] = "پارامتر گروه استخدامی", ["CalcTemplate"] = "الگوی محاسبه", ["TemplateItem"] = "قلم الگوی محاسبه",
        ["EmployeeTemplate"] = "الگوی کارمند", ["PayRun"] = "حقوق ماه", ["RunLine"] = "قلم فیش حقوق", ["RunLoanDeduction"] = "کسر قسط", ["Attendance"] = "کارکرد", ["AttendanceCenter"] = "کارکرد مرکز هزینه",
        ["AttendanceInput"] = "مقدار ورودی کارکرد", ["Loan"] = "وام و مساعده", ["SalaryPayment"] = "پرداخت حقوق", ["SalaryPaymentLine"] = "ردیف پرداخت حقوق",
        ["VoucherTemplate"] = "سند الگو", ["VoucherTemplateLine"] = "ردیف سند الگو", ["LaborRate"] = "نرخ دستمزد", ["LaborRateRun"] = "نرخ دستمزد ماه", ["OverheadRate"] = "نرخ سربار",
        ["AllocationSheet"] = "جدول تسهیم", ["AllocationSheetCenter"] = "مرکز جدول تسهیم", ["AllocationSheetFlow"] = "سهم جدول تسهیم", ["ServiceBase"] = "مبنای تسهیم", ["ServiceBaseLine"] = "ردیف مبنای تسهیم",
    };

    private static readonly Dictionary<string, string> Fields = new()
    {
        ["FileName"] = "نام فایل", ["SizeBytes"] = "حجم (بایت)", ["UploadedByName"] = "پیوست‌کننده",
        ["Title"] = "عنوان", ["Code"] = "کد", ["Description"] = "شرح", ["Notes"] = "توضیحات", ["IsActive"] = "فعال", ["IsOpening"] = "اول دوره",
        ["Amount"] = "مبلغ", ["VatAmount"] = "ارزش افزوده", ["Debit"] = "بدهکار", ["Credit"] = "بستانکار", ["Total"] = "جمع",
        ["Fee"] = "کارمزد", ["DocNo"] = "شماره", ["DocDate"] = "تاریخ", ["VoucherDate"] = "تاریخ سند", ["Date"] = "تاریخ",
        ["DueDate"] = "سررسید", ["TempNo"] = "شماره موقت", ["VoucherNo"] = "شماره دائم", ["Status"] = "وضعیت",
        ["PersonId"] = "شخص", ["SupplierId"] = "تأمین‌کننده", ["TypeId"] = "نوع", ["AccountId"] = "حساب",
        ["CashBoxId"] = "صندوق", ["BankAccountId"] = "حساب بانکی", ["ImprestFundId"] = "تنخواه‌گردان", ["BankId"] = "بانک",
        ["CostFactorId"] = "عامل هزینه", ["CostCenterId"] = "مرکز هزینه", ["RowNo"] = "ردیف", ["SerialNo"] = "شماره چک",
        ["SayadId"] = "شناسه صیادی", ["Instrument"] = "نوع", ["RefNo"] = "شماره پیگیری", ["InvoiceNo"] = "شماره فاکتور",
        ["InvoiceDate"] = "تاریخ فاکتور", ["DisplayName"] = "نام نمایشی", ["FirstName"] = "نام", ["LastName"] = "نام خانوادگی",
        ["CompanyName"] = "نام شرکت", ["NationalId"] = "کد/شناسه ملی", ["EconomicCode"] = "کد اقتصادی", ["Mobile"] = "موبایل",
        ["Phone"] = "تلفن", ["Email"] = "ایمیل", ["Iban"] = "شبا", ["AccountNo"] = "شماره حساب", ["CardNo"] = "شماره کارت",
        ["Branch"] = "شعبه", ["Direction"] = "جهت", ["Kind"] = "نوع", ["Number"] = "شماره", ["Subject"] = "موضوع",
        ["IsReturned"] = "مسترد شده", ["ReturnDate"] = "تاریخ استرداد", ["Operation"] = "عملیات", ["FromStatus"] = "وضعیت قبلی",
        ["Detail1Id"] = "تفصیلی ۱", ["Detail2Id"] = "تفصیلی ۲", ["Detail3Id"] = "تفصیلی ۳", ["Detail4Id"] = "تفصیلی ۴",
        ["Detail5Id"] = "تفصیلی ۵", ["Detail6Id"] = "تفصیلی ۶", ["FiscalYearId"] = "سال مالی", ["Type"] = "نوع",
        ["CreatedBy"] = "ثبت‌کننده", ["CreatedAt"] = "زمان ثبت", ["UpdatedAt"] = "زمان اصلاح", ["ApprovedBy"] = "تأییدکننده",
        ["ApprovedAt"] = "زمان تأیید", ["SortOrder"] = "ترتیب", ["ParentId"] = "والد", ["RoleId"] = "نقش",
        ["LineKind"] = "نوع ردیف", ["TaxPercent"] = "درصد مالیات", ["TollPercent"] = "درصد عوارض", ["PersianYear"] = "سال",
        ["FollowUpNo"] = "شماره پیگیری", ["FollowUpDate"] = "تاریخ پیگیری", ["LeafId"] = "برگ", ["MaxAmount"] = "سقف مبلغ",
        ["HolderPersonId"] = "تنخواه‌دار", ["DetailTypeId"] = "گروه تفصیلی", ["SourceDocType"] = "نوع فرم مبدأ",
        ["SourceDocumentId"] = "شناسه فرم مبدأ", ["Percent"] = "درصد", ["Nature"] = "ماهیت", ["Behavior"] = "رفتار",
        ["CounterAccountId"] = "معین طرف حساب", ["Side"] = "طرف", ["IsSystemGenerated"] = "سند خودکار", ["SourceModule"] = "زیرسیستم",
        ["ReceivedChequeId"] = "چک دریافتی", ["IssuedChequeId"] = "چک صادره", ["BankGuaranteeId"] = "ضمانت‌نامه بانکی",
        ["BookId"] = "دفترچه", ["No"] = "شماره", ["VoidReason"] = "علت ابطال", ["VoidDate"] = "تاریخ ابطال",
        ["ReceivedDate"] = "تاریخ دریافت", ["FromNo"] = "از شماره", ["ToNo"] = "تا شماره", ["Series"] = "سری",
        ["Fee"] = "کارمزد", ["FeeFactorId"] = "عامل هزینه کارمزد", ["FeeCenterId"] = "مرکز هزینه کارمزد",
        ["FromKind"] = "نوع مبدأ", ["FromId"] = "مبدأ", ["ToKind"] = "نوع مقصد", ["ToId"] = "مقصد",
        ["DrawerName"] = "صاحب حساب چک", ["IsDefault"] = "پیش‌فرض", ["IsSystem"] = "سیستمی",
        ["UploadedAt"] = "زمان بارگذاری", ["UploadedBy"] = "بارگذاری‌کننده", ["FileName"] = "نام فایل", ["ContentType"] = "نوع فایل",
        ["SizeBytes"] = "حجم فایل (بایت)", ["AccountKind"] = "نوع حساب", ["PersonKind"] = "نوع شخص", ["Gender"] = "جنسیت",
        ["PersonGroupId"] = "گروه شخص", ["CityId"] = "شهر", ["ProvinceId"] = "استان", ["Address"] = "نشانی", ["PostalCode"] = "کد پستی",
        ["IsForeign"] = "تبعه خارجی", ["TaxPayerType"] = "نوع مودی", ["BirthDate"] = "تاریخ تولد", ["FatherName"] = "نام پدر",
        ["PassportNo"] = "شماره گذرنامه", ["MaritalStatus"] = "وضعیت تأهل", ["ForeignNationalCode"] = "کد فراگیر اتباع",
        ["Website"] = "وب‌سایت", ["FullName"] = "نام کامل", ["NationalityId"] = "تابعیت", ["LegalType"] = "نوع شخصیت حقوقی",
        ["RegistrationNo"] = "شماره ثبت", ["RegistrationDate"] = "تاریخ ثبت", ["RegistrationCityId"] = "محل ثبت",
        ["IdNumber"] = "شماره شناسنامه", ["IdIssueCityId"] = "محل صدور", ["BirthCityId"] = "محل تولد",
        ["ContactRoleId"] = "سمت رابط", ["AddressTypeId"] = "نوع نشانی", ["BranchCode"] = "کد شعبه", ["IbanCode"] = "کد بانک در شبا",
        ["CardPrefixes"] = "پیش‌شماره کارت", ["CategoryId"] = "جدول پایه", ["SystemKey"] = "کلید سیستمی", ["OwnerModule"] = "ماژول مالک",
        ["VoucherId"] = "سند حسابداری", ["PeriodNo"] = "شماره دوره", ["StartDate"] = "تاریخ شروع", ["EndDate"] = "تاریخ پایان",
        ["Level"] = "سطح", ["LevelNo"] = "شماره سطح", ["IsRequired"] = "اجباری", ["IsStandard"] = "استاندارد",
        ["CodeFrom"] = "از کد", ["CodeTo"] = "تا کد", ["Digits"] = "تعداد رقم", ["CurrencyId"] = "ارز", ["CurrencyAmount"] = "مبلغ ارزی",
        ["ExchangeRate"] = "نرخ ارز", ["Quantity"] = "مقدار", ["UnitId"] = "واحد", ["CostNature"] = "ماهیت هزینه",
        ["CostFunction"] = "وظیفه هزینه", ["Function"] = "وظیفه", ["VariablePercent"] = "درصد متغیر", ["CenterTypeId"] = "نوع مرکز",
        ["CenterId"] = "مرکز هزینه", ["TargetCenterId"] = "مرکز مقصد", ["AllocationBaseId"] = "مبنای تسهیم",
        ["AbsorptionBaseId"] = "مبنای جذب", ["AllocationOrder"] = "ترتیب تسهیم", ["ManagerPersonId"] = "مسئول مرکز",
        ["FromBankAccountId"] = "از حساب بانکی", ["FromCashBoxId"] = "از صندوق", ["ToStatus"] = "وضعیت جدید",
        ["PayableKind"] = "نوع سند پرداختنی", ["CancelDate"] = "تاریخ ابطال", ["ExpiryDate"] = "تاریخ اعتبار", ["IssueDate"] = "تاریخ صدور",
        ["ItemId"] = "کالا", ["WarehouseId"] = "انبار", ["PartyId"] = "طرف حساب", ["DocType"] = "نوع سند", ["CustomerId"] = "مشتری", ["SourceId"] = "شناسه فرم سازنده", ["SourceLineId"] = "ردیف مبدأ",
        ["UnitPrice"] = "فی", ["Discount"] = "تخفیف", ["GrossAmount"] = "جمع ناخالص", ["DiscountAmount"] = "جمع تخفیف", ["EnteredPrice"] = "فی واردشده", ["UnitCost"] = "بهای واحد",
        ["ValidUntil"] = "اعتبار تا", ["Terms"] = "شرایط", ["QuoteId"] = "پیش‌فاکتور", ["InvoiceId"] = "فاکتور", ["InvoiceKind"] = "نوع فاکتور", ["SourceKind"] = "دریافت/پرداخت", ["Price"] = "قیمت",
        ["PriceListId"] = "لیست قیمت", ["CreditLimit"] = "سقف اعتبار", ["CreditPolicy"] = "رد شدن از سقف", ["TermDays"] = "مهلت پرداخت (روز)", ["NegativePolicy"] = "منفی شدن مانده",
        ["AssetId"] = "دارایی", ["Method"] = "روش استهلاک", ["LifeMonths"] = "عمر مفید (ماه)", ["AnnualRate"] = "نرخ سالانه", ["SalvageValue"] = "ارزش اسقاط", ["ServiceDate"] = "تاریخ بهره‌برداری",
        ["OpeningDate"] = "تاریخ اول دوره", ["OpeningAccumulated"] = "استهلاک انباشته اول دوره", ["LocationId"] = "محل استقرار", ["CustodianId"] = "تحویل‌گیرنده", ["Funding"] = "روش تأمین",
        ["AddedMonths"] = "افزایش عمر (ماه)", ["AssetTypeId"] = "نوع دارایی", ["PurchaseInvoiceId"] = "فاکتور خرید", ["ReceiptLineId"] = "ردیف رسید", ["UnitNo"] = "چندمین عدد", ["PurchaseReturnId"] = "برگشت از خرید", ["OutCost"] = "بهای خارج‌شده", ["OutAccumulated"] = "استهلاک خارج‌شده", ["AssetAccountId"] = "معین دارایی", ["AccumulatedAccountId"] = "معین استهلاک انباشته",
        ["IsIntangible"] = "نامشهود", ["ExpenseAccountId"] = "معین هزینه استهلاک", ["RateNote"] = "مبنای پیشنهاد", ["TradeLimit"] = "نصاب معاملات کوچک", ["Months"] = "تعداد ماه",
        ["Count1"] = "شمارش اول", ["Count2"] = "شمارش دوم", ["Count3"] = "شمارش سوم", ["BookQuantity"] = "موجودی سیستم", ["SurplusPrice"] = "فی اضافی", ["Note"] = "توضیح",
        ["ClosedBy"] = "بسته‌شده توسط", ["ClosedAt"] = "زمان بستن", ["GroupId"] = "گروه", ["SalesPrice"] = "قیمت فروش", ["MinStock"] = "نقطه سفارش", ["Barcode"] = "بارکد", ["TaxItemId"] = "شناسه مودیان",
        ["VatExempt"] = "معاف از ارزش افزوده", ["KeeperId"] = "انباردار",
        ["FromDate"] = "از تاریخ", ["OrgUnitId"] = "واحد سازمانی", ["ParentUnitId"] = "واحد بالاتر", ["UnitTypeId"] = "نوع واحد", ["PositionId"] = "پست", ["ParentPositionId"] = "پست بالاتر",
        ["RankId"] = "رده سازمانی", ["JobId"] = "شغل", ["IsHead"] = "رئیس واحد", ["Headcount"] = "ظرفیت", ["Duties"] = "شرح وظایف", ["EmployeeId"] = "کارمند", ["SubstituteId"] = "جانشین",
        ["FieldTitle"] = "فیلد", ["TextValue"] = "متن", ["NumberValue"] = "عدد", ["DateValue"] = "تاریخ", ["RefTitle"] = "مقدار", ["RecordDate"] = "تاریخ", ["RecordNo"] = "شماره", ["CreatedByName"] = "ثبت‌کننده",
        ["MenuGroup"] = "گروه منو", ["Revision"] = "ویرایش طرح", ["CurrentVersion"] = "نسخه منتشرشده", ["VersionNo"] = "نسخه", ["PublishedAt"] = "زمان انتشار", ["PublishedBy"] = "منتشرکننده",
        ["DeliveryDate"] = "موعد تحویل", ["Reserve"] = "رزرو موجودی", ["CustomerRef"] = "شماره سفارش مشتری", ["SupplierRef"] = "شماره پیش‌فاکتور فروشنده", ["CloseReason"] = "علت بستن", ["OrderLineId"] = "ردیف سفارش",
        ["SalesOrderLineId"] = "ردیف سفارش فروش", ["PurchaseOrderLineId"] = "ردیف سفارش خرید", ["RequestLineId"] = "ردیف درخواست خرید", ["InquiryId"] = "استعلام", ["RequesterId"] = "درخواست‌کننده", ["NeededBy"] = "تاریخ نیاز",
        ["Deadline"] = "مهلت جواب", ["WinnerId"] = "فروشنده انتخاب‌شده", ["DeliveryDays"] = "مدت تحویل (روز)", ["PaymentTerms"] = "شرایط پرداخت", ["LineRowNo"] = "ردیف", ["Factor"] = "ضریب", ["PackUnitId"] = "واحد فرعی", ["PackQuantity"] = "مقدار واحد فرعی",
        ["LotNo"] = "شماره سری", ["LotId"] = "سری ساخت", ["ProductionDate"] = "تاریخ تولید", ["ExpiryDate"] = "تاریخ انقضا", ["LotTracking"] = "رهگیری سری", ["ShelfLifeDays"] = "عمر مفید (روز)", ["ExpiryAlertDays"] = "یادآوری انقضا (روز)", ["LotQuarantine"] = "قرنطینه سری تازه", ["IsLegacy"] = "پیش از رهگیری", ["LineId"] = "ردیف",
        ["ImportFileId"] = "پرونده خرید خارجی", ["FileId"] = "پرونده", ["RegistrationNo"] = "ثبت سفارش", ["Incoterm"] = "شرایط تحویل", ["Weight"] = "وزن", ["Basis"] = "مبنای تقسیم", ["RateDate"] = "تاریخ نرخ", ["RunDate"] = "تاریخ تسعیر", ["Rate"] = "نرخ",
        ["FirstDate"] = "اولین نوبت", ["Repeat"] = "تکرار", ["Occurrences"] = "تعداد نوبت", ["DoneThrough"] = "انجام‌شده تا", ["ForecastKind"] = "نوع قلم", ["ExpectedDate"] = "تاریخ مورد انتظار", ["Excluded"] = "حساب نشود", ["MinBalance"] = "حداقل موجودی", ["ReceivableDays"] = "مهلت مشتری (روز)", ["PayableDays"] = "مهلت پرداخت (روز)",
        ["CustomerDelay"] = "دیرکرد مشتری (روز)", ["OverdueDays"] = "رسیدن طلب گذشته (روز)", ["DoubtfulDays"] = "طلب مشکوک (روز)", ["CollectDays"] = "وصول چک (روز کاری)", ["UseOrders"] = "حساب کردن سفارش‌ها", ["UsePayroll"] = "حساب کردن حقوق", ["PayDay"] = "روز پرداخت حقوق",
        ["PartyInCurrency"] = "حساب طرف مقابل ارزی", ["CurrencyFee"] = "کارمزد ارزی", ["DecimalPlaces"] = "رقم اعشار", ["FxRevaluation"] = "تسعیر", ["AsOf"] = "تا تاریخ", ["Gain"] = "سود تسعیر", ["Loss"] = "زیان تسعیر", ["Note"] = "توضیح", ["PayableKind"] = "طرف بستانکار",
        ["Control"] = "خرج بیش از بودجه", ["ControlUnbudgeted"] = "کنترل هزینه بی‌بودجه", ["BudgetId"] = "بودجه", ["BudgetLineId"] = "ردیف بودجه", ["FactorId"] = "عامل هزینه", ["M1"] = "ماه 1", ["M2"] = "ماه 2", ["M3"] = "ماه 3", ["M4"] = "ماه 4", ["M5"] = "ماه 5", ["M6"] = "ماه 6", ["M7"] = "ماه 7", ["M8"] = "ماه 8", ["M9"] = "ماه 9", ["M10"] = "ماه 10", ["M11"] = "ماه 11", ["M12"] = "ماه 12",
        ["ProductId"] = "محصول", ["BomId"] = "فرمول ساخت", ["OutputWarehouseId"] = "انبار محصول", ["WorkOrderId"] = "دستور تولید", ["ReleasedAt"] = "زمان آزادسازی", ["LeadTimeDays"] = "مدت تأمین (روز کاری)",
        ["MinOrderQuantity"] = "کمترین مقدار سفارش", ["OrderMultiple"] = "مضرب سفارش", ["ManHoursPerDay"] = "نفر-ساعت در روز", ["MachineHoursPerDay"] = "ماشین-ساعت در روز",
        ["Reason"] = "علت", ["UserId"] = "کاربر برنامه",
    };

    /// <summary>عنوان فارسی مقدارهای شمارشی (enum) رایج؛ «فیلد:مقدار» بر «مقدار» مقدم است.</summary>
    private static readonly Dictionary<string, string> EnumTitles = new()
    {
        ["Cash"] = "نقد", ["Bank"] = "بانکی", ["Cheque"] = "چک", ["SpendCheque"] = "خرج چک دریافتی",
        ["InBox"] = "در صندوق", ["InCollection"] = "در جریان وصول", ["Collected"] = "وصول‌شده", ["Bounced"] = "برگشتی",
        ["Legal"] = "حقوقی", ["Returned"] = "عودت‌شده", ["Spent"] = "خرج‌شده",
        ["Issued"] = "صادره", ["Cleared"] = "پاس‌شده", ["Cancelled"] = "باطل",
        ["Direction:Issued"] = "پرداختی", ["Direction:Received"] = "دریافتی",
        ["PromissoryNote"] = "سفته", ["BankGuarantee"] = "ضمانت‌نامه بانکی", ["Other"] = "سایر",
        ["Draft"] = "پیش‌نویس", ["Temporary"] = "موقت", ["Permanent"] = "دائم", ["Void"] = "باطل",
        ["Opening"] = "افتتاحیه", ["Normal"] = "عادی", ["Closing"] = "اختتامیه", ["ClosingTemporary"] = "بستن حساب‌های موقت",
        ["Open"] = "باز", ["Locked"] = "قفل", ["Closed"] = "بسته",
        ["Approved"] = "تأییدشده", ["Archived"] = "بایگانی", ["Control:None"] = "فقط گزارش", ["Control:Warn"] = "هشدار", ["Control:Block"] = "ممنوع", ["Basis:ToDate"] = "تا پایان ماه", ["Basis:Year"] = "کل سال", ["Amendment"] = "متمم", ["Kind:Transfer"] = "جابه‌جایی",
        ["ForecastKind:SalesInvoice"] = "فاکتور فروش", ["ForecastKind:PurchaseInvoice"] = "فاکتور خرید", ["ForecastKind:Expense"] = "شناسایی هزینه", ["ForecastKind:AssetPurchase"] = "خرید دارایی", ["ForecastKind:AssetSale"] = "فروش دارایی", ["ForecastKind:ImportCost"] = "هزینه خرید خارجی", ["ForecastKind:ReceivedCheque"] = "چک دریافتنی", ["ForecastKind:IssuedCheque"] = "چک پرداختنی", ["ForecastKind:SalesOrder"] = "سفارش فروش", ["ForecastKind:PurchaseOrder"] = "سفارش خرید", ["ForecastKind:Salary"] = "حقوق", ["ForecastKind:Insurance"] = "بیمه حقوق", ["ForecastKind:PayrollTax"] = "مالیات حقوق", ["ForecastKind:CurrencyDebt"] = "بدهی ارزی",
        ["Repeat:Once"] = "یک‌بار", ["Repeat:Weekly"] = "هر هفته", ["Repeat:Monthly"] = "هر ماه", ["Repeat:Quarterly"] = "هر سه ماه", ["Repeat:HalfYearly"] = "هر شش ماه", ["Repeat:Yearly"] = "هر سال", ["Direction:In"] = "دریافت", ["Direction:Out"] = "پرداخت",
        ["Planned"] = "در برنامه", ["Released"] = "آزادشده", ["Counting"] = "در حال شمارش", ["StraightLine"] = "خط مستقیم", ["Declining"] = "نزولی", ["Immediate"] = "زیر حد نصاب", ["InUse"] = "در اختیار", ["InStock"] = "در انبار", ["PurchaseInvoice"] = "فاکتور خرید", ["Out"] = "خارج‌شده", ["Acquire"] = "تحصیل", ["Improve"] = "مخارج بعدی", ["Move"] = "جابه‌جایی", ["Sale"] = "فروش", ["Scrap"] = "کنارگذاری", ["Blank"] = "سفید", ["Used"] = "استفاده‌شده", ["Available"] = "نزد ما", ["Delivered"] = "نزد ذی‌نفع",
        ["Basis:Value"] = "ارزش", ["Basis:Quantity"] = "مقدار", ["Basis:Weight"] = "وزن", ["FxRevaluation:None"] = "ندارد", ["Free"] = "آزاد", ["Quarantine"] = "قرنطینه", ["Blocked"] = "مسدود", ["LotTracking:None"] = "ندارد", ["LotTracking:Lot"] = "سری ساخت", ["LotExpiry"] = "سری ساخت و انقضا", ["Operating"] = "عملیاتی", ["NonOperating"] = "غیرعملیاتی",
        ["ChequeBook"] = "دسته‌چک", ["PromissoryNoteBook"] = "دفتر سفته",
        ["Expense"] = "هزینه", ["Kind:Payment"] = "پرداخت", ["LineKind:Payment"] = "پرداخت به طرف حساب", ["Kind:Receipt"] = "دریافت",
        ["Trade"] = "تجاری", ["Deposit"] = "واگذاری به بانک", ["Collect"] = "وصول", ["Bounce"] = "برگشت",
        ["ReturnToDrawer"] = "عودت به صاحب چک", ["Withdraw"] = "برگشت از واگذاری", ["Clear"] = "پاس", ["Cancel"] = "ابطال",
        ["Individual"] = "حقیقی", ["Legal:Individual"] = "حقیقی",
    };

    private static readonly string[] AmountFields =
        ["MinBalance", "Amount", "VatAmount", "Debit", "Credit", "Total", "Fee", "MaxAmount", "CurrencyAmount"];

    public static string Entity(string name) => Entities.GetValueOrDefault(name, name);

    /// <summary>فرم‌ها و تعریف‌های اصلی برای فیلتر گزارش (ردیف‌ها همراه فرمشان می‌آیند).</summary>
    public static readonly string[] Roots =
    [
        "Voucher", "Receipt", "Payment", "Transfer", "ImprestSettlement", "ChequeOperation", "Guarantee", "ExpenseInvoice",
        "Person", "Account", "DetailType", "DetailAccount", "FiscalYear", "PostingTemplate", "CostCenter", "CostFactor",
        "CostCenterType", "CashBox", "BankAccount", "ImprestFund", "CashPlan", "CashDate", "CashForecastSetting", "TransactionType", "InstrumentBook", "BankGuarantee",
        "Bank", "LookupItem", "PersonRoleType", "VatRate", "CompanyProfile", "WorkYear", "BusinessProcess", "FormQuery", "CustomReport",
        "SalesInvoice", "SalesReturn", "Quote", "SalesOrder", "PurchaseRequest", "PurchaseInquiry", "PurchaseOrder", "ImportFile", "ImportCost", "ImportCostType", "Currency", "CurrencyRate", "Revaluation", "PriceList", "CustomerTerms", "PurchaseInvoice", "PurchaseReturn", "Item", "ItemGroup", "MeasureUnit", "Warehouse", "Lot", "StockDoc", "StockCount", "Budget", "BudgetChange", "Bom", "WorkOrder", "ProductionReport", "Asset", "AssetGroup", "Employee", "OrgUnit", "Position", "Assignment", "Substitute", "CustomForm", "FormRecord",
    ];

    public static string Field(string name) => Fields.GetValueOrDefault(name, name);

    public static string Action(char action) => action switch
    {
        'I' => "ایجاد",
        'U' => "اصلاح",
        'D' => "حذف",
        _ => "تأیید",
    };

    /// <summary>ترتیب نمایش: عنوان‌ها و مبالغ اول، فیلدهای فنی آخر.</summary>
    public static int Order(string field) => field switch
    {
        "Title" or "DisplayName" or "DocNo" or "RowNo" => 0,
        "DocDate" or "Date" or "VoucherDate" => 1,
        _ when AmountFields.Contains(field) => 2,
        "CreatedBy" or "CreatedAt" or "UpdatedAt" => 9,
        _ => 5,
    };

    public static string? Value(string field, JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return null;
            case JsonValueKind.True:
                return "بله";
            case JsonValueKind.False:
                return "خیر";
            case JsonValueKind.Number:
                return AmountFields.Contains(field) && v.TryGetDecimal(out var d)
                    ? d.ToString("#,0.####", CultureInfo.InvariantCulture)
                    : v.GetRawText();
            case JsonValueKind.String:
                var s = v.GetString()!;
                if (EnumTitles.TryGetValue($"{field}:{s}", out var specific) || EnumTitles.TryGetValue(s, out specific))
                    return specific;
                if (s.Length == 10 && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    return PersianDate.ToPersian(date);
                if (s.Length >= 19 && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                    return PersianDate.ToPersianDateTime(dt);
                return s;
            default:
                return v.GetRawText();
        }
    }
}
