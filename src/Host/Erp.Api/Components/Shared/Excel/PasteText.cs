using System.Text;

namespace Erp.Api.Components.Shared.Excel;

/// <summary>ستونی که از اکسل چسبانده می‌شود؛ Aliases نام‌های دیگر سرستون.</summary>
public sealed record PasteColumn(string Title, params string[] Aliases)
{
    public bool Matches(string header)
    {
        var key = ExcelImport.Key(header);
        return key == ExcelImport.Key(Title) || Aliases.Any(a => ExcelImport.Key(a) == key);
    }
}

/// <summary>متن جدولی کلیپ‌بورد اکسل (ستون‌ها با Tab، سلول چندخطی داخل گیومه).</summary>
public static class PasteText
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int MaxRows = 2000;

    public static List<string[]> Parse(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        void EndCell() { row.Add(cell.ToString().Trim()); cell.Clear(); }
        void EndRow()
        {
            EndCell();
            if (row.Any(c => c.Length > 0)) rows.Add([.. row]);
            row.Clear();
        }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c is '\r' or '\n' ? ' ' : c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0 && text.IndexOf('"', i + 1) > 0) quoted = true;
            else if (c == '\t') EndCell();
            else if (c == '\n') EndRow();
            else if (c != '\r') cell.Append(c);
        }
        EndRow();
        return rows;
    }

    /// <summary>ستون هر خانه: اگر سطر اول سرستون است از روی نام، وگرنه به ترتیب ستون‌های فرم.</summary>
    public static (int?[] Map, bool HasHeader) Detect(List<string[]> rows, IReadOnlyList<PasteColumn> columns)
    {
        var width = rows.Max(r => r.Length);
        var map = new int?[width];
        var found = 0;
        for (var c = 0; c < rows[0].Length; c++)
            for (var k = 0; k < columns.Count; k++)
                if (rows[0][c].Length > 0 && columns[k].Matches(rows[0][c]) && !map.Contains(k)) { map[c] = k; found++; break; }
        if (found > 0) return (map, true);
        for (var c = 0; c < width && c < columns.Count; c++) map[c] = c;
        return (map, false);
    }

    /// <summary>
    /// پیدا کردن یک قلم با متن سلول: «کد»، «کد - عنوان» یا عنوان کامل. اکسل صفرهای اول کد را حذف می‌کند؛
    /// کد بدون صفر هم اگر یکتا باشد پذیرفته است.
    /// </summary>
    public static T? Find<T>(IEnumerable<T> items, string? text, Func<T, string?> code, Func<T, string> title) where T : class
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var list = items as IReadOnlyCollection<T> ?? items.ToList();
        text = Erp.SharedKernel.Text.PersianText.Normalize(text).Trim();
        var first = text.Split([' ', '-'], 2, StringSplitOptions.RemoveEmptyEntries)[0];
        if (list.FirstOrDefault(i => code(i) == text) is { } exact) return exact;
        if (Single(list.Where(i => title(i) == text)) is { } byTitle) return byTitle;
        if (first != text && list.FirstOrDefault(i => code(i) == first) is { } byFirst) return byFirst;
        return first.All(char.IsAsciiDigit) && first == text
            ? Single(list.Where(i => code(i)?.TrimStart('0') == text.TrimStart('0'))) : null;
    }

    private static T? Single<T>(IEnumerable<T> found) where T : class
    {
        var two = found.Take(2).ToList();
        return two.Count == 1 ? two[0] : null;
    }
}
