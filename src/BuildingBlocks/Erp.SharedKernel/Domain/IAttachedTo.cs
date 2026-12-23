namespace Erp.SharedKernel.Domain;

/// <summary>
/// رکوردی که با نام و شناسه (نه کلید خارجی) به رکورد هر ماژولی وصل است؛ در لاگ تغییرات زیر همان رکورد می‌آید.
/// </summary>
public interface IAttachedTo
{
    string EntityName { get; }
    long EntityId { get; }
}
