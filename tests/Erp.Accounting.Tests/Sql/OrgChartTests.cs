using Erp.BaseData.Application.Lookups;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Costing.Application;
using Erp.Costing.Application.Centers;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.Personnel.Application;
using Erp.Personnel.Contracts;
using Erp.Personnel.Domain;
using Erp.SharedKernel.Domain;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>چارت سازمانی: ساختار تاریخ‌دار، قاعده پست بالاتر، ظرفیت، انتصاب، جانشین و مسیر تأیید.</summary>
[Collection(SqlCollection.Name)]
public class OrgChartTests(SqlFixture db)
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static Seed? _seed;
    private static int _no;

    private sealed record Seed(int Workshop, int Center, int Job, short Role, int Root, int Sales, int Ceo, int SalesHead, int Expert);

    private static SaveOrgUnitRequest Unit(string code, string title, int? parent = null, string from = "1404/01/01", string? end = null) => new(code, title, from, null, parent, null, end);

    private Task<int> Position(string title, int unit, bool head = false, int count = 1, int? parent = null, string from = "1404/01/01") =>
        db.Run<OrgService, int>(async s => await s.CreatePositionAsync(new SavePositionRequest(await s.NextPositionCodeAsync(default), title, from, unit, null, null, parent, head, count), default));

    private Task<int> Assign(int position, int employee, string from = "1404/02/01", AssignmentKind kind = AssignmentKind.Main, string? end = null) =>
        db.Run<AssignmentService, int>(s => s.CreateAsync(new SaveAssignmentRequest(position, employee, kind, from, end), default));

    private Task<OrgChartDto> Chart(string date) => db.Run<OrgService, OrgChartDto>(s => s.GetAsync(date, default));

    private Task<List<ApprovalStepDto>> Path(int employee, string date) => db.Run<OrgService, List<ApprovalStepDto>>(s => s.ApprovalPathAsync(employee, date, default));

    private async Task<int> Employee(Seed s, string lastName)
    {
        var person = await db.Run<PersonService, int>(p => p.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "چارت", LastName = lastName, NationalId = PersonTests.NewNationalCode(), RoleIds = [s.Role]
        }, default));
        return await db.Run<EmployeeService, int>(e => e.CreateAsync(new SaveEmployeeRequest(person, $"CH{Interlocked.Increment(ref _no):000}", s.Workshop, null, ContractType.Temporary, "1403/01/15", null,
            InsuranceStatus.NotInsured, 0, s.Center), default));
    }

    private async Task<Seed> SeedAsync()
    {
        await Lock.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var role = (await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default))).Single(r => r.Code == RoleCodes.Employee).Id;
            var workshop = await db.Run<WorkshopService, int>(s => s.CreateAsync(new SaveWorkshopRequest("9900445577", "کارگاه تست چارت"), default));
            var job = await db.Run<JobService, int>(s => s.CreateAsync(new SaveJobRequest("کارشناس تست چارت", null), default));
            var type = (await db.Run<Erp.Costing.Application.Setup.CostSetupService, List<CostCenterTypeDto>>(s => s.GetCenterTypesAsync(true, default)))
                .First(t => t.Function == Erp.Costing.Contracts.CostFunction.Admin && t.IsSystem);
            var center = await db.Run<CostCenterService, int>(s => s.CreateAsync(new SaveCostCenterRequest { Title = "اداری تست چارت", CenterTypeId = type.Id }, default));
            var root = await db.Run<OrgService, int>(s => s.CreateUnitAsync(Unit("CT", "شرکت چارت"), default));
            var sales = await db.Run<OrgService, int>(s => s.CreateUnitAsync(Unit("CT01", "فروش چارت", root), default));
            var ceo = await Position("مدیرعامل چارت", root, head: true);
            var head = await Position("مدیر فروش چارت", sales, head: true);
            var expert = await Position("کارشناس فروش چارت", sales, count: 2);
            return _seed = new Seed(workshop, center, job, role, root, sales, ceo, head, expert);
        }
        finally { Lock.Release(); }
    }

    [Fact]
    public async Task Manager_comes_from_unit_heads_and_can_be_overridden()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var chart = await Chart("1404/06/01");
        PositionDto P(int id) => chart.Positions.Single(p => p.Id == id);
        Assert.Equal(s.SalesHead, P(s.Expert).ManagerId);
        Assert.Equal(s.Ceo, P(s.SalesHead).ManagerId);
        Assert.Null(P(s.Ceo).ManagerId);
        Assert.Equal(s.SalesHead, chart.Units.Single(u => u.Id == s.Sales).HeadPositionId);
        Assert.DoesNotContain((await Chart("1403/12/01")).Units, u => u.Id == s.Root); // پیش از ایجاد

        var second = await Assert.ThrowsAsync<DomainException>(() => Position("رئیس دوم", s.Sales, head: true));
        Assert.Contains("دو رئیس", second.Message);

        // پست بالاترِ دستی که حلقه می‌سازد
        var loop = await Assert.ThrowsAsync<DomainException>(() => db.Run<OrgService>(x => x.UpdatePositionAsync(s.Ceo, P(s.Ceo).StateId,
            new SavePositionRequest(P(s.Ceo).Code, "مدیرعامل چارت", "1404/01/01", s.Root, ParentPositionId: s.Expert, IsHead: true), default)));
        Assert.Contains("به خودش گزارش", loop.Message);

        var cycle = await Assert.ThrowsAsync<DomainException>(() => db.Run<OrgService>(x => x.UpdateUnitAsync(s.Root, chart.Units.Single(u => u.Id == s.Root).StateId, Unit("CT", "شرکت چارت", s.Sales), default)));
        Assert.Contains("زیرمجموعه خودش", cycle.Message);

        var used = await Assert.ThrowsAsync<DomainException>(() => db.Run<OrgService>(x => x.DeleteUnitAsync(s.Sales, default)));
        Assert.Contains("پست دارد", used.Message);
    }

    [Fact]
    public async Task Structure_change_from_a_date_keeps_the_past()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var a = await db.Run<OrgService, int>(x => x.CreateUnitAsync(Unit("CT80", "انبار قدیم", s.Root), default));
        await db.Run<OrgService>(x => x.UpdateUnitAsync(a, null, Unit("CT80", "انبار و لجستیک", s.Sales, "1405/01/01"), default));
        var before = (await Chart("1404/12/29")).Units.Single(u => u.Id == a);
        var after = (await Chart("1405/01/01")).Units.Single(u => u.Id == a);
        Assert.Equal(("انبار قدیم", (int?)s.Root), (before.Title, before.ParentUnitId));
        Assert.Equal(("انبار و لجستیک", (int?)s.Sales), (after.Title, after.ParentUnitId));
        Assert.Equal(2, after.History.Count);

        var twice = await Assert.ThrowsAsync<DomainException>(() => db.Run<OrgService>(x => x.UpdateUnitAsync(a, null, Unit("CT80", "تکراری", s.Root, "1405/01/01"), default)));
        Assert.Contains("همان را اصلاح کنید", twice.Message);

        // پایان واحد با پست باز ممکن نیست؛ بی‌پست می‌شود
        var post = await Position("انباردار چارت", a);
        var open = await Assert.ThrowsAsync<DomainException>(() => db.Run<OrgService>(x => x.UpdateUnitAsync(a, after.StateId, Unit("CT80", "انبار و لجستیک", s.Sales, "1405/01/01", "1405/06/31"), default)));
        Assert.Contains("فعال نیست", open.Message);
        await db.Run<OrgService>(x => x.DeletePositionAsync(post, default));
        await db.Run<OrgService>(x => x.UpdateUnitAsync(a, after.StateId, Unit("CT80", "انبار و لجستیک", s.Sales, "1405/01/01", "1405/06/31"), default));
        Assert.DoesNotContain((await Chart("1405/07/01")).Units, u => u.Id == a);
        await db.Run<OrgService>(x => x.DeleteUnitStateAsync(a, after.StateId, default));
        await db.Run<OrgService>(x => x.DeleteUnitAsync(a, default));
    }

    [Fact]
    public async Task Process_walks_up_the_chart_with_substitutes()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var ranks = await db.Run<FormReferenceService, List<ReferenceDto>>(x => x.SearchAsync(FieldType.Lookup, "org_rank", null, default));
        var top = ranks.Single(r => r.Title == "معاون");
        var division = await db.Run<OrgService, int>(x => x.CreateUnitAsync(Unit("CP9", "معاونت فرایند", s.Root), default));
        var office = await db.Run<OrgService, int>(x => x.CreateUnitAsync(Unit("CP901", "اداره فرایند", division), default));
        var deputy = await db.Run<OrgService, int>(async x => await x.CreatePositionAsync(new SavePositionRequest(await x.NextPositionCodeAsync(default), "معاون فرایند", "1404/01/01", division, null, (int)top.Id, null, true, 1), default));
        var head = await Position("رئیس اداره فرایند", office, head: true);
        var expert = await Position("کارشناس فرایند", office, count: 3);
        var (staff, boss, big, stand) = (await Employee(s, "کارشناس"), await Employee(s, "رئیس اداره"), await Employee(s, "معاون"), await Employee(s, "جانشین"));
        foreach (var (post, who) in new[] { (expert, staff), (head, boss), (deputy, big), (expert, stand) }) await Assign(post, who);
        foreach (var (user, who) in new[] { (501, staff), (502, boss), (503, big), (504, stand) }) await db.Run<EmployeeUserService>(x => x.LinkAsync(user, who, default));

        var form = FormTemplates.Build("payment");
        string Key(string title) => form.Fields.Single(f => f.Title == title).Key;
        var id = await db.Run<FormDesignService, int>(x => x.CreateAsync("وجه چارتی تست", null, null, null, default));
        await db.Run<FormDesignService>(x => x.SaveDraftAsync(id, new SaveFormDraftRequest("وجه چارتی تست", null, null, form), default));
        await db.Run<FormDesignService, int>(x => x.PublishAsync(id, default));
        var code = (await db.Run<FormDesignService, FormDesignDto>(x => x.GetAsync(id, default))).Code;
        var process = await db.Run<ProcessDesignService, int>(x => x.CreateAsync("تأیید وجه چارتی", $"form:{code}", "amount", null, default));
        await db.Run<ProcessDesignService, int>(x => x.PublishAsync(process, default)); // الگو بی‌هیچ تغییری منتشر می‌شود

        // کارشناس می‌فرستد؛ پیش مدیر مستقیمش می‌رود
        async Task<long> Send(decimal amount)
        {
            using var _ = TestAccess.As(new Restricted(501, Erp.SharedKernel.Security.FormPermission.Of(code, "view"), Erp.SharedKernel.Security.FormPermission.Of(code, "create")));
            var fresh = await db.Run<FormRecordService, NewFormDto>(x => x.NewAsync(code, default));
            fresh.Values[Key("درخواست‌کننده")].RefId = staff;
            (fresh.Values[Key("پرداخت به")].RefId, fresh.Values[Key("مبلغ (ریال)")].Number, fresh.Values[Key("بابت")].Text) = ((await db.Run<PersonService, List<PersonListItemDto>>(x => x.SearchAsync(null, null, null, false, default)))[0].Id, amount, "تست");
            var record = await db.Run<FormRecordService, long>(x => x.CreateAsync(code, new SaveFormRecordRequest("1405/06/01", fresh.Values), default));
            return await db.Run<ProcessTaskService, long>(x => x.StartAsync("FormRecord", record, default));
        }
        async Task<InboxItemDto?> Task_(int user, long run)
        {
            using var _ = TestAccess.As(new Restricted(user));
            return (await db.Run<ProcessTaskService, InboxDto>(x => x.ListAsync(InboxView.Open, null, null, default))).Items.SingleOrDefault(i => i.InstanceId == run);
        }
        async Task Approve(int user, long run)
        {
            var task = (await Task_(user, run))!;
            using var _ = TestAccess.As(new Restricted(user));
            await db.Run<ProcessTaskService, string>(x => x.DecideAsync(task.TaskId, "O1", null, null, default));
        }

        var first = await Send(900_000_000);
        Assert.NotNull(await Task_(502, first));
        Assert.Null(await Task_(503, first));
        await Approve(502, first);
        Assert.NotNull(await Task_(503, first)); // بیش از سقف: یک پله بالاتر
        await Approve(503, first);
        Assert.Null(await Task_(503, first));

        // رئیس اداره نیست: کار بازش در کارتابل جانشین هم می‌آید و کار تازه یک‌راست به جانشین می‌رسد
        var waiting = await Send(1000);
        await db.Run<SubstituteService, int>(x => x.SaveAsync(null, new SaveSubstituteRequest(boss, stand, "1405/01/01"), default));
        Assert.NotNull(await Task_(504, waiting));
        var direct = await Send(1000);
        Assert.Null(await Task_(502, direct));
        await Approve(504, direct);
        var done = await db.Run<ProcessMonitorService, (List<MonitorRowDto> Rows, bool More)>(x => x.ListAsync(process, InstanceStatus.Completed, false, null, default));
        Assert.Equal([direct, first], done.Rows.Select(r => r.Id));

        // پله به پله تا رده معاون، و رئیس واحدی که در فرم آمده
        async Task<string> People(AssigneeRule rule) => string.Join("|", (await db.Run<AssigneeResolver, List<AssigneeSlot>>(x => x.ResolveAsync(rule, new FormScope(form, new FormValues { Fields = { [Key("واحد")] = new() { RefId = office } } }), staff, null, _ => null, new DateOnly(2026, 8, 1), default))).Select(x => x.Role));
        Assert.Equal("رئیس اداره فرایند|معاون فرایند", await People(new AssigneeRule { Kind = AssigneeKind.ManagerChain, UntilRank = new AssigneeRef(top.Id, top.Title) }));
        Assert.Equal("رئیس اداره فرایند", await People(new AssigneeRule { Kind = AssigneeKind.ManagerChain, Levels = 1 }));
        Assert.Equal("رئیس اداره فرایند", await People(new AssigneeRule { Kind = AssigneeKind.UnitHead, Field = Key("واحد") }));
        Assert.Contains(await db.Run<ProcessDesignService, AssigneeOptionsDto>(x => x.OptionsAsync(default)) is { } o ? o.Positions : [], x => x.Title == "معاون فرایند (معاونت فرایند)");
    }

    [Fact]
    public async Task Capacity_and_single_main_assignment_are_enforced()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var post = await Position("پست ظرفیت", s.Sales);
        var other = await Position("پست مقصد", s.Sales);
        var (x, y) = (await Employee(s, "ظرفیت یک"), await Employee(s, "ظرفیت دو"));
        await Assign(post, x);
        Assert.Contains("ظرفیت پست", (await Assert.ThrowsAsync<DomainException>(() => Assign(post, y))).Message);
        await Assign(post, y, kind: AssignmentKind.Acting); // سرپرست در ظرفیت نیست
        Assert.Contains("پیش از آن", (await Assert.ThrowsAsync<DomainException>(() => Assign(other, y, "1403/06/01"))).Message);

        // جابه‌جایی: انتصاب قبلی تا روز پیش بسته می‌شود
        await Assign(other, x, "1405/01/01");
        var list = (await db.Run<AssignmentService, List<AssignmentDto>>(a => a.ListAsync(x, false, default))).OrderBy(a => a.StartDate).ToList();
        Assert.Equal(["1404/12/29", null], list.Select(a => a.EndDate));
        Assert.Contains("دو انتصاب اصلی", (await Assert.ThrowsAsync<DomainException>(() => Assign(post, x, "1404/12/01"))).Message);
        Assert.Contains("سابقه انتصاب", (await Assert.ThrowsAsync<DomainException>(() => db.Run<OrgService>(o => o.DeletePositionAsync(post, default)))).Message);
        Assert.Contains("چارت سازمانی", (await Assert.ThrowsAsync<DomainException>(() => db.Run<EmployeeService>(e => e.DeleteAsync(x, default)))).Message);

        // پشتیبان دیتابیس
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand($"INSERT hr.Assignments (PositionId, EmployeeId, Kind, StartDate) VALUES ({post}, {x}, 1, '2026-06-01')", c);
        Assert.Equal(50480, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);

        // ترک کار پست را آزاد می‌کند، بدون دست زدن به انتصاب
        await db.Run<EmployeeService>(e => e.LeaveAsync(x, "1405/05/31", null, default));
        await Assign(other, await Employee(s, "ظرفیت سه"), "1405/06/01");
    }

    [Fact]
    public async Task Approval_path_uses_substitute_skips_vacant_and_never_the_requester()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var (ceo, head, expert, helper) = (await Employee(s, "مدیرعامل"), await Employee(s, "مدیرفروش"), await Employee(s, "کارشناس"), await Employee(s, "همکار"));
        await Assign(s.Ceo, ceo);
        await Assign(s.Expert, expert);
        await Assign(s.Expert, helper);

        // پست مدیر خالی است: از آن رد می‌شود
        var vacant = await Path(expert, "1404/03/01");
        Assert.Equal(2, vacant.Count);
        Assert.Contains("خالی", vacant[0].SkipReason);
        Assert.Contains("مدیرعامل", Assert.Single(vacant[1].People));

        await Assign(s.SalesHead, head, "1404/04/01");
        Assert.Contains("مدیرفروش", Assert.Single((await Path(expert, "1404/04/01"))[0].People));

        // مدیر در مرخصی است و جانشینش خود درخواست‌دهنده: به مدیر بالاتر می‌رود؛ برای همکار، جانشین تأیید می‌کند
        await db.Run<SubstituteService, int>(x => x.SaveAsync(null, new SaveSubstituteRequest(head, expert, "1404/05/01", "1404/05/10", "مرخصی"), default));
        var own = await Path(expert, "1404/05/05");
        Assert.Contains("خود درخواست‌دهنده", own[0].SkipReason);
        Assert.Contains("مدیرعامل", Assert.Single(own[1].People));
        Assert.Contains("جانشین", Assert.Single((await Path(helper, "1404/05/05"))[0].People));
        Assert.Contains("مدیرفروش", Assert.Single((await Path(helper, "1404/05/11"))[0].People));

        var overlap = await Assert.ThrowsAsync<DomainException>(() => db.Run<SubstituteService, int>(x => x.SaveAsync(null, new SaveSubstituteRequest(head, helper, "1404/05/08"), default)));
        Assert.Contains("جانشین دیگری", overlap.Message);
        Assert.Contains("پستی ندارد", (await Assert.ThrowsAsync<DomainException>(async () => await Path(await Employee(s, "بی‌پست"), "1404/05/05"))).Message);
    }

    [Fact]
    public async Task Import_checks_all_rows_and_saves_nothing_on_error()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var employee = await Employee(s, "اکسل");
        var number = (await db.Run<OrgService, List<OrgEmployeeDto>>(x => x.EmployeesAsync(default))).Single(e => e.Id == employee).PersonnelNo;
        OrgImportRow U(string code, string? parent) => new(false, code, $"واحد {code}", parent, "1404/01/01", null, null, null, null, false, 1, null, []);
        OrgImportRow P(string code, string unit, bool head, string? parent, params string[] people) => new(true, code, $"پست {code}", unit, "1404/01/01", null, null, null, null, head, 1, parent, [.. people]);

        List<OrgImportRow> bad = [U("CT90", "CT"), U("CT9001", "CT99"), P("CTP1", "CT90", true, null, number), P("CTP2", "CT90", true, null), P("CTP3", "CT90", false, "CTP1", "نیست")];
        var errors = await db.Run<OrgService, List<string?>>(x => x.ImportAsync(bad, true, default));
        Assert.Null(errors[0]);
        Assert.Contains("CT99", errors[1]);
        Assert.Null(errors[2]);
        Assert.Contains("دو رئیس", errors[3]);
        Assert.Contains("پیدا نشد", errors[4]);
        Assert.DoesNotContain((await Chart("1404/06/01")).Units, u => u.Code == "CT90");

        List<OrgImportRow> good = [U("CT90", "CT"), U("CT9001", "CT90"), P("CTP1", "CT90", true, null, number), P("CTP3", "CT9001", false, null)];
        Assert.All(await db.Run<OrgService, List<string?>>(x => x.ImportAsync(good, true, default)), Assert.Null);
        var chart = await Chart("1404/06/01");
        var head = chart.Positions.Single(p => p.Code == "CTP1");
        Assert.Equal(employee, Assert.Single(head.Holders).EmployeeId);
        Assert.Equal(head.Id, chart.Positions.Single(p => p.Code == "CTP3").ManagerId); // واحد بی‌رئیس ← رئیس واحد بالاتر
    }

    [Fact]
    public async Task Reports_user_link_and_lookups_work()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        Assert.Contains(await db.Run<LookupService, List<LookupItemDto>>(x => x.GetItemsAsync("org_rank", null, false, default)), l => l.Title == "مدیرعامل");
        var employee = await Employee(s, "گزارش");
        var unit = await db.Run<OrgService, int>(x => x.CreateUnitAsync(new SaveOrgUnitRequest("CT70", "واحد گزارش", "1404/01/01", null, s.Root), default));
        var post = await db.Run<OrgService, int>(x => x.CreatePositionAsync(new SavePositionRequest("CTR1", "پست گزارش", "1404/01/01", unit, s.Job, Headcount: 3), default));
        await Assign(post, employee);
        foreach (var (key, _, _) in OrgReportService.Types)
        {
            var report = await db.Run<OrgReportService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync(key, "1404/06/01", default));
            if (key == "vacant") Assert.Equal(2m, report.Rows.Single(r => (string?)r["code"] == "CTR1")["free"]);
            if (key == "mismatch") Assert.Contains(report.Rows, r => (string?)r["name"] == "چارت گزارش"); // شغل پرونده خالی است
            if (key == "capacity") Assert.Equal(3m, report.Rows.Single(r => (string?)r["title"] == "واحد گزارش")["count"]);
        }

        var other = await Employee(s, "کاربر");
        await db.Run<EmployeeUserService>(x => x.LinkAsync(77, employee, default));
        Assert.Contains("کاربر دیگری", (await Assert.ThrowsAsync<DomainException>(() => db.Run<EmployeeUserService>(x => x.LinkAsync(78, employee, default)))).Message);
        await db.Run<EmployeeUserService>(x => x.LinkAsync(77, other, default));
        Assert.Equal(other, (await db.Run<EmployeeUserService, List<EmployeeUserDto>>(x => x.ListAsync(default))).Single(u => u.UserId == 77).EmployeeId);
    }
}
