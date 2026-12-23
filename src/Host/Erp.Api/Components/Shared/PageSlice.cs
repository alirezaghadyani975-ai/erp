using Microsoft.JSInterop;

namespace Erp.Api.Components.Shared;

/// <summary>
/// صفحه‌بندی گزارش‌های بلند (دفتر، کاردکس، تراز تا سطح تفصیلی، گزارش جدولی) که مرتب‌سازی سرستون ندارند: گزارش فقط
/// ردیف‌های <see cref="Of"/> را می‌کشد و زیر جدول <c>PageBar</c> می‌گذارد. جمع‌ها و اکسل با همه ردیف‌ها کار می‌کنند.
/// دکمه چاپ باید <see cref="PrintAsync"/> را صدا بزند تا همه ردیف‌ها چاپ شوند، نه فقط این صفحه.
/// </summary>
public sealed class PageSlice(int size = 200)
{
    /// <summary>چاپ بیشتر از این تعداد ردیف طولانی است (ده هزار ردیف نزدیک یک دقیقه) و اول پرسیده می‌شود.</summary>
    private const int LongPrint = 2000;

    private object? _source;
    private bool _all;

    public int Size => size;
    public int Count { get; private set; }
    public int Page { get; private set; }
    public int Pages => (Count + size - 1) / size;
    public bool Active => Count > size && !_all;

    /// <summary>ردیف‌های همین صفحه؛ با گزارش تازه از صفحه اول.</summary>
    public IEnumerable<T> Of<T>(IReadOnlyList<T> rows)
    {
        if (!ReferenceEquals(rows, _source)) (_source, Count, Page) = (rows, rows.Count, 0);
        return _all || rows.Count <= size ? rows : rows.Skip(Page * size).Take(size).ToList();
    }

    public void Go(int page) => Page = Math.Clamp(page, 0, Math.Max(0, Pages - 1));

    public async Task PrintAsync(IJSRuntime js, Action stateHasChanged)
    {
        if (Count > LongPrint && !await js.InvokeAsync<bool>("confirm", Timeout.InfiniteTimeSpan,
                $"این گزارش {Count:#,0} ردیف دارد و آماده شدنش برای چاپ ممکن است بیش از یک دقیقه طول بکشد. برای این حجم، بازه کوتاه‌تر یا خروجی اکسل بهتر است. باز هم چاپ شود؟")) return;
        _all = true;
        stateHasChanged();
        await Task.Delay(50); // همه ردیف‌ها به مرورگر برسند
        try { await js.InvokeVoidAsync("print", Timeout.InfiniteTimeSpan); } // تا بستن پنجره چاپ منتظر می‌ماند
        finally
        {
            _all = false;
            stateHasChanged();
        }
    }
}
