using Erp.BaseData.Application.Calendar;
using Erp.BaseData.Domain.Taxes;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Formulas;
using Erp.SharedKernel.Security;

namespace Erp.Accounting.Tests.Sql;

[Collection(SqlCollection.Name)]
public class WorkCalendarTests(SqlFixture db)
{
    private static DateOnly D(string s) => PersianDate.Parse(s);

    /// <summary>۱۴۰۵ با پنجشنبه و جمعه تعطیل، سه‌شنبه ۷ مهر تعطیل و جمعه ۱۰ مهر کاری.</summary>
    private static readonly WorkCalendar Calendar = new([new WorkCalendar.Year(1405, new HashSet<DayOfWeek> { DayOfWeek.Thursday, DayOfWeek.Friday }, new Dictionary<DateOnly, bool> { [D("1405/07/07")] = true, [D("1405/07/10")] = false })]);

    [Fact]
    public void Holidays_are_skipped_only_in_defined_years()
    {
        Assert.Equal(DayOfWeek.Wednesday, D("1405/07/01").DayOfWeek);
        Assert.True(Calendar.IsHoliday(D("1405/07/02")) && Calendar.IsHoliday(D("1405/07/07")));
        Assert.False(Calendar.IsHoliday(D("1405/07/10")) || Calendar.IsHoliday(D("1404/07/04")));
        // ۱ تا ۱۰ مهر: پنجشنبه ۲، جمعه ۳، سه‌شنبه ۷ و پنجشنبه ۹ تعطیل
        Assert.Equal(6, Calendar.WorkDays(D("1405/07/01"), D("1405/07/10")));
        Assert.Equal(10, WorkCalendar.Everyday.WorkDays(D("1405/07/01"), D("1405/07/10")));
        Assert.Equal(0, Calendar.WorkDays(D("1405/07/10"), D("1405/07/01")));
        Assert.Equal(D("1405/07/04"), Calendar.AddWorkDays(D("1405/07/01"), 1));
        Assert.Equal(D("1405/07/01"), Calendar.AddWorkDays(D("1405/07/04"), -1));
    }

    [Fact]
    public void Deadline_counts_only_hours_of_working_days()
    {
        static DateTime Utc(string date, int hour) => PersianDate.IranDayStartUtc(D(date)).AddHours(hour);
        // چهارشنبه ۱۰ صبح + یک روز = شنبه ۱۰ صبح؛ چهار ساعت همان روز می‌ماند
        Assert.Equal(Utc("1405/07/04", 10), Calendar.AddHoursUtc(Utc("1405/07/01", 10), 24));
        Assert.Equal(Utc("1405/07/01", 14), Calendar.AddHoursUtc(Utc("1405/07/01", 10), 4));
        // کاری که جمعه برسد از شنبه حساب می‌شود
        Assert.Equal(Utc("1405/07/04", 2), Calendar.AddHoursUtc(Utc("1405/07/03", 15), 2));
        // از سال تعریف‌شده به سال بی‌تقویم
        Assert.Equal(Utc("1406/01/03", 10), Calendar.AddHoursUtc(Utc("1405/12/29", 10), 72));
        Assert.Equal(Utc("1405/07/02", 10), WorkCalendar.Everyday.AddHoursUtc(Utc("1405/07/01", 10), 24));
    }

    [Fact]
    public void Official_holidays_are_known_for_1405_and_close_for_others()
    {
        var list = IranHolidays.Of(1405);
        foreach (var (date, title) in new[] { ("1405/04/04", "عاشورا"), ("1405/05/13", "اربعین"), ("1405/12/19", "عید فطر"), ("1405/11/22", "پیروزی انقلاب اسلامی") })
            Assert.Contains(list, h => h.Date == D(date) && h.Title == title && !h.IsTentative);
        Assert.Contains(list, h => h.Date == D("1405/01/01") && h.Title == "عید نوروز، عید فطر");
        // تاریخ‌های رسمی ۱۴۰۳: عید فطر ۲۲ فروردین، عاشورا ۲۶ تیر، اربعین ۴ شهریور؛ محاسبه حداکثر یک روز فرق دارد
        var past = IranHolidays.Of(1403);
        foreach (var (date, title) in new[] { ("1403/01/22", "عید فطر"), ("1403/04/26", "عاشورا"), ("1403/06/04", "اربعین"), ("1403/03/28", "عید قربان") })
            Assert.Contains(past, h => h.IsTentative && h.Title == title && Math.Abs(h.Date.DayNumber - D(date).DayNumber) <= 1);
        for (var y = 1400; y <= 1450; y++) Assert.InRange(IranHolidays.Of(y).Count, 20, 30);
    }

    [Fact]
    public void Formula_counts_working_days()
    {
        decimal? Var(string n) => n == "F1" ? D("1405/07/01").DayNumber : D("1405/07/10").DayNumber;
        Assert.Equal(6, Formula.Parse("WORKDAYS(F1, F2)").Evaluate(Var, Calendar));
        Assert.Equal(10, Formula.Parse("WORKDAYS(F1, F2)").Evaluate(Var));
        Assert.Equal(D("1405/07/05").DayNumber, Formula.Parse("ADDWORKDAYS(F1, 2)").Evaluate(Var, Calendar));
    }

    [Fact]
    public async Task Calendar_of_a_year_changes_forms_and_deadlines()
    {
        if (!db.Enabled) return;
        const int year = 1405;
        var form = FormTemplates.Build("leave");
        string Key(string title) => form.Fields.Single(f => f.Title == title).Key;
        var id = await db.Run<FormDesignService, int>(s => s.CreateAsync("مرخصی تقویمی", null, "leave", null, default));
        await db.Run<FormDesignService, int>(s => s.PublishAsync(id, default));
        var code = (await db.Run<FormDesignService, FormDesignDto>(s => s.GetAsync(id, default))).Code;
        async Task<decimal?> Days()
        {
            var view = await db.Run<FormRecordService, NewFormDto>(s => s.NewAsync(code, default));
            (view.Values[Key("از تاریخ")].Date, view.Values[Key("تا تاریخ")].Date) = (D("1405/07/01"), D("1405/07/10"));
            FormEngine.Compute(view.Form.Definition, view.Values);
            return view.Values[Key("تعداد روز")].Number;
        }

        Assert.Null((await db.Run<WorkCalendarService, WorkYearDto>(s => s.GetAsync(year, default))).Id);
        Assert.Equal(10, await Days()); // بدون تقویم: روزهای معمولی
        try
        {
            await db.Run<WorkCalendarService, int>(s => s.SaveAsync(new(year, [DayOfWeek.Thursday, DayOfWeek.Friday], [new(D("1405/07/07"), true, "تعطیلی کارخانه"), new(D("1405/07/10"), false, "جمعه کاری")]), default));
            Assert.Equal(6, await Days());
            // اصلاح: ردیف مانده همان می‌ماند، ردیف برداشته‌شده می‌رود
            await db.Run<WorkCalendarService, int>(s => s.SaveAsync(new(year, [DayOfWeek.Friday], [new(D("1405/07/07"), true, "تعمیرات")]), default));
            var saved = await db.Run<WorkCalendarService, WorkYearDto>(s => s.GetAsync(year, default));
            Assert.Equal((DayOfWeek.Friday, "تعمیرات"), (saved.Weekend.Single(), saved.Days.Single().Title));
            Assert.Equal(7, await Days());
            await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkCalendarService, int>(s => s.SaveAsync(new(year, [DayOfWeek.Friday], [new(D("1406/07/07"), true, "سال دیگر")]), default)));
            await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkCalendarService, int>(s => s.SaveAsync(new(year, [.. Enum.GetValues<DayOfWeek>()], []), default)));
            using (TestAccess.As(new Restricted(5))) await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<WorkCalendarService, int>(s => s.SaveAsync(new(year, [], []), default)));
        }
        finally { await db.Run<WorkCalendarService>(s => s.DeleteAsync(year, default)); }
        Assert.Equal(10, await Days());
    }
}
