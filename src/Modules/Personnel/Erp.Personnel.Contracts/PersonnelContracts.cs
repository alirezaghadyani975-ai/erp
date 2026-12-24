namespace Erp.Personnel.Contracts;

/// <summary>نوع قرارداد کار (hr.Employees.ContractType).</summary>
public enum ContractType : byte
{
    Permanent = 1,
    Temporary = 2,
    PartTime = 3,
    Project = 4
}

/// <summary>وضعیت بیمه کارمند (hr.Employees.InsuranceStatus).</summary>
public enum InsuranceStatus : byte
{
    Insured = 1,
    /// <summary>بازنشسته شاغل: سهم بیمه متفاوت (قابل تنظیم در اقلام).</summary>
    RetiredWorking = 2,
    NotInsured = 3
}

/// <summary>وضعیت پرونده پرسنلی (hr.Employees.Status).</summary>
public enum EmployeeStatus : byte
{
    Active = 1,
    Suspended = 2,
    Left = 3
}

/// <summary>نوع انتصاب (hr.Assignments.Kind).</summary>
public enum AssignmentKind : byte
{
    Main = 1,
    /// <summary>پست دوم، هم‌زمان با پست اصلی.</summary>
    Secondary = 2,
    /// <summary>سرپرست موقت پست؛ در ظرفیت پست حساب نمی‌شود.</summary>
    Acting = 3
}

/// <summary>
/// نگاشت فقط‌خواندنی پرونده پرسنلی با شخص و کارگاه برای ماژول حقوق (ToSqlQuery روی hr.Employees).
/// </summary>
public sealed class EmployeeRef
{
    public const string Sql = """
        SELECT e.Id, e.PersonId, e.PersonnelNo, p.DisplayName, p.NationalId, e.WorkshopId, w.Title AS WorkshopTitle, e.CostCenterId,
               e.ChildrenCount, CAST(CASE WHEN p.MaritalStatus = 2 THEN 1 ELSE 0 END AS BIT) AS IsMarried,
               e.InsuranceStatus, e.[Status], e.HireDate, e.LeaveDate,
               w.EmployeeRate, w.EmployerRate, w.UnemploymentRate, e.InsuranceNo, j.Title AS JobTitle, j.InsuranceJobCode,
               e.Education, e.JobCategory, e.EmploymentType, e.TaxExemption, e.ServiceLocation, e.Iban
        FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId JOIN hr.Workshops w ON w.Id = e.WorkshopId
        LEFT JOIN hr.Jobs j ON j.Id = e.JobId
        """;

    public int Id { get; init; }
    public int PersonId { get; init; }
    public string PersonnelNo { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? NationalId { get; init; }
    public int WorkshopId { get; init; }
    public string WorkshopTitle { get; init; } = "";
    public int CostCenterId { get; init; }
    public byte ChildrenCount { get; init; }
    public bool IsMarried { get; init; }
    public InsuranceStatus InsuranceStatus { get; init; }
    public EmployeeStatus Status { get; init; }
    public DateOnly HireDate { get; init; }
    public DateOnly? LeaveDate { get; init; }
    public decimal EmployeeRate { get; init; }
    public decimal EmployerRate { get; init; }
    public decimal UnemploymentRate { get; init; }
    public string? InsuranceNo { get; init; }
    public string? JobTitle { get; init; }
    public string? InsuranceJobCode { get; init; }
    public byte? Education { get; init; }
    public byte? JobCategory { get; init; }
    public byte EmploymentType { get; init; }
    public byte TaxExemption { get; init; }
    public byte ServiceLocation { get; init; }
    public string? Iban { get; init; }
}

/// <summary>کارگاه بیمه برای سربرگ لیست (ToSqlQuery روی hr.Workshops).</summary>
public sealed class WorkshopRef
{
    public const string Sql = "SELECT Id, Code, Title, EmployerName, Branch, ContractRow, Address FROM hr.Workshops";

    public int Id { get; init; }
    public string Code { get; init; } = "";
    public string Title { get; init; } = "";
    public string? EmployerName { get; init; }
    public string? Branch { get; init; }
    public string ContractRow { get; init; } = "000";
    public string? Address { get; init; }
}

/// <summary>مشخصات هویتی شخص برای لیست بیمه و فایل مالیات (ToSqlQuery روی base.Persons و جدول‌های پایه).</summary>
public sealed class PersonInfoRef
{
    public const string Sql = """
        SELECT p.Id, p.FirstName, p.LastName, p.FatherName, p.Gender, p.BirthDate, p.IdNumber, p.IsForeign,
               bc.Title AS BirthCity, ic.Title AS IssueCity, n.Title AS Nationality
        FROM base.Persons p
        LEFT JOIN base.LookupItems bc ON bc.Id = p.BirthCityId
        LEFT JOIN base.LookupItems ic ON ic.Id = p.IdIssueCityId
        LEFT JOIN base.LookupItems n ON n.Id = p.NationalityId
        """;

    public int Id { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string? FatherName { get; init; }
    /// <summary>۱ مرد، ۲ زن</summary>
    public byte? Gender { get; init; }
    public DateOnly? BirthDate { get; init; }
    public string? IdNumber { get; init; }
    public bool IsForeign { get; init; }
    public string? BirthCity { get; init; }
    public string? IssueCity { get; init; }
    public string? Nationality { get; init; }
}

/// <summary>یک نفر در مسیر تأیید؛ کارمند بی‌کاربر هم می‌آید تا معلوم باشد کار پیش کیست.</summary>
/// <param name="Kind">۱ شاغل، ۲ سرپرست موقت، ۳ جانشین.</param>
public sealed record OrgMemberRef(int EmployeeId, int? UserId, string Name, byte Kind);

/// <summary>یک پست با کسانی که امروز می‌توانند به جایش تصمیم بگیرند.</summary>
/// <param name="RankOrder">ترتیب رده از بالا به پایین؛ خالی = رده ندارد.</param>
public sealed record OrgPostRef(int PositionId, string Title, int? RankId, int? RankOrder, IReadOnlyList<OrgMemberRef> Members);

/// <summary>
/// چارت سازمانی برای فرایندساز. تنها قاعده «چه کسی تأیید می‌کند» همین‌جاست (OrgDay.ApprovalPath): شاغل، بعد سرپرست، بعد جانشین؛
/// پله‌ای که کسی ندارد نمی‌آید و هیچ‌کس درخواست خودش را تأیید نمی‌کند.
/// </summary>
public interface IOrgDirectory
{
    /// <summary>مدیران یک کارمند از مدیر مستقیم تا بالا.</summary>
    Task<List<OrgPostRef>> ManagersAsync(int employeeId, DateOnly date, CancellationToken ct);

    /// <summary>تصمیم‌گیرنده‌های یک پست؛ خالی = کسی نیست.</summary>
    Task<OrgPostRef?> PositionAsync(int positionId, int? requesterId, DateOnly date, CancellationToken ct);

    /// <summary>رئیس یک واحد؛ اگر خودِ درخواست‌دهنده است یا نیست، رئیس واحد بالاتر.</summary>
    Task<OrgPostRef?> UnitHeadAsync(int unitId, int? requesterId, DateOnly date, CancellationToken ct);

    /// <summary>ترتیب یک رده از بالا به پایین.</summary>
    Task<int?> RankOrderAsync(int rankId, CancellationToken ct);

    /// <summary>خود کارمند، یا جانشینش اگر امروز نیست.</summary>
    Task<List<OrgMemberRef>> PresentAsync(IReadOnlyCollection<int> employeeIds, DateOnly date, CancellationToken ct);

    /// <summary>کارمندِ یک کاربر برنامه.</summary>
    Task<(int Id, string Name)?> EmployeeOfAsync(int userId, CancellationToken ct);

    /// <summary>کارمندانی که امروز نیستند و این کارمند جانشین حاضرشان است.</summary>
    Task<List<int>> StandsInForAsync(int employeeId, DateOnly date, CancellationToken ct);
}
