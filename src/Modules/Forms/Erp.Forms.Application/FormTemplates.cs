using Erp.Forms.Domain;

namespace Erp.Forms.Application;

/// <summary>فرم‌های آماده برای شروع؛ بعد از ساخت مثل هر فرم دیگری قابل تغییرند.</summary>
public static class FormTemplates
{
    public sealed record Template(string Key, string Title, string Description, string MenuGroup);

    public static readonly IReadOnlyList<Template> All =
    [
        new("purchase", "درخواست خرید", "درخواست کالا یا خدمت از واحدها، با ردیف کالا، مقدار و برآورد مبلغ.", "درخواست‌ها"),
        new("leave", "درخواست مرخصی", "مرخصی روزانه یا ساعتی کارکنان با محاسبه تعداد روز.", "کارکنان"),
        new("mission", "درخواست مأموریت", "مأموریت کارکنان با مقصد، مدت و برآورد هزینه.", "کارکنان"),
        new("payment", "درخواست وجه", "درخواست پرداخت به شخص یا شرکت با مبلغ، بابت و مهلت.", "درخواست‌ها"),
    ];

    public static FormDefinition Build(string key)
    {
        var d = new FormDefinition();
        void Requester()
        {
            d.Add(FieldType.Employee, "درخواست‌کننده", f => (f.Required, f.Default, f.InList) = (true, "me", true));
            d.Add(FieldType.OrgUnit, "واحد", f => f.InList = true);
        }
        switch (key)
        {
            case "purchase":
            {
                Requester();
                d.Add(FieldType.Date, "تاریخ نیاز", f => f.Required = true);
                d.Add(FieldType.Choice, "فوریت", f => (f.Options, f.Default, f.InList) = (["عادی", "فوری"], "عادی", true));
                var why = d.Add(FieldType.LongText, "علت فوریت", f => f.Required = true);
                why.ShowIf = new ShowRule(d.Fields[3].Key, "فوری");
                var lines = d.Add(FieldType.Table, "اقلام درخواستی", f => f.Required = true);
                d.AddTo(lines.Columns, FieldType.Item, "کالا");
                d.AddTo(lines.Columns, FieldType.Text, "شرح (اگر کالا تعریف نشده)");
                var quantity = d.AddTo(lines.Columns, FieldType.Number, "مقدار", f => (f.Required, f.Min) = (true, 0.001m));
                var price = d.AddTo(lines.Columns, FieldType.Amount, "برآورد فی");
                var total = d.AddTo(lines.Columns, FieldType.Computed, "برآورد مبلغ", f => (f.Formula, f.Total) = ($"{quantity.Key} * {price.Key}", true));
                d.Add(FieldType.Computed, "جمع برآورد", f => (f.Formula, f.InList) = ($"SUM_{total.Key}", true));
                d.Add(FieldType.LongText, "توضیحات");
                break;
            }
            case "leave":
            {
                d.Add(FieldType.Employee, "کارمند", f => (f.Required, f.Default, f.InList) = (true, "me", true));
                var kind = d.Add(FieldType.Choice, "نوع مرخصی", f => (f.Options, f.Required, f.Default, f.InList) = (["استحقاقی", "استعلاجی", "بدون حقوق"], true, "استحقاقی", true));
                var hourly = d.Add(FieldType.YesNo, "ساعتی است");
                var from = d.Add(FieldType.Date, "از تاریخ", f => (f.Required, f.InList) = (true, true));
                var to = d.Add(FieldType.Date, "تا تاریخ", f => (f.Required, f.InList, f.ShowIf) = (true, true, new ShowRule(hourly.Key, "0")));
                d.Add(FieldType.Number, "ساعت مرخصی", f => (f.Required, f.Min, f.Max, f.ShowIf) = (true, 0.5m, 8, new ShowRule(hourly.Key, "1")));
                d.Add(FieldType.Computed, "تعداد روز", f => (f.Formula, f.InList, f.ShowIf, f.Help) = ($"WORKDAYS({from.Key}, {to.Key})", true, new ShowRule(hourly.Key, "0"), "بدون تعطیلات، اگر تقویم کاری سال تعریف شده باشد"));
                d.Add(FieldType.Employee, "جانشین در این مدت");
                d.Add(FieldType.LongText, "علت", f => f.ShowIf = new ShowRule(kind.Key, "بدون حقوق"));
                d.Rules.Add(new FormRule { Formula = $"IF({hourly.Key} = 1, 1, {to.Key} >= {from.Key})", Message = "«تا تاریخ» نباید پیش از «از تاریخ» باشد." });
                break;
            }
            case "mission":
            {
                Requester();
                d.Add(FieldType.Lookup, "شهر مقصد", f => (f.Source, f.Required, f.InList) = ("city", true, true));
                d.Add(FieldType.Text, "محل یا شرکت مقصد");
                var from = d.Add(FieldType.Date, "تاریخ رفت", f => (f.Required, f.InList) = (true, true));
                var to = d.Add(FieldType.Date, "تاریخ برگشت", f => f.Required = true);
                d.Add(FieldType.Computed, "تعداد روز", f => (f.Formula, f.InList) = ($"{to.Key} - {from.Key} + 1", true));
                d.Add(FieldType.Choice, "وسیله سفر", f => f.Options = ["هواپیما", "قطار", "خودروی شرکت", "خودروی شخصی"]);
                d.Add(FieldType.LongText, "هدف مأموریت", f => f.Required = true);
                var lines = d.Add(FieldType.Table, "برآورد هزینه");
                d.AddTo(lines.Columns, FieldType.Text, "شرح", f => f.Required = true);
                var amount = d.AddTo(lines.Columns, FieldType.Amount, "مبلغ", f => (f.Required, f.Total) = (true, true));
                d.Add(FieldType.Computed, "جمع هزینه", f => f.Formula = $"SUM_{amount.Key}");
                d.Rules.Add(new FormRule { Formula = $"{to.Key} >= {from.Key}", Message = "«تاریخ برگشت» نباید پیش از «تاریخ رفت» باشد." });
                break;
            }
            case "payment":
                Requester();
                d.Add(FieldType.Person, "پرداخت به", f => (f.Required, f.InList) = (true, true));
                d.Add(FieldType.Amount, "مبلغ (ریال)", f => (f.Required, f.Min, f.InList) = (true, 1, true));
                d.Add(FieldType.Date, "مهلت پرداخت");
                d.Add(FieldType.CostCenter, "مرکز هزینه");
                d.Add(FieldType.AppDocument, "بابت فاکتور یا فرم", f => f.Help = "شماره فاکتور خرید، شناسایی هزینه یا هر فرم دیگر برنامه");
                d.Add(FieldType.LongText, "بابت", f => f.Required = true);
                break;
        }
        return d;
    }
}
