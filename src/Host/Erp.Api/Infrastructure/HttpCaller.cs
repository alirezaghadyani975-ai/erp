using System.Text;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.SharedKernel.Domain;
using Microsoft.AspNetCore.DataProtection;

namespace Erp.Api.Infrastructure;

/// <summary>
/// صدا زدن وب‌سرویسی که مدیر تعریف کرده. مسیر از طرح فرم می‌آید ولی از زیر آدرس همان وب‌سرویس بیرون نمی‌رود، انتقال (redirect) دنبال نمی‌شود
/// و کلید محرمانه فقط به همان آدرس فرستاده می‌شود.
/// </summary>
public sealed class HttpCaller(HttpClient client, IDataProtectionProvider protection) : IHttpCaller
{
    private const int MaxResponse = 1024 * 1024;

    private IDataProtector Protector => protection.CreateProtector("Erp.Forms.Connections");

    public string Protect(string secret) => Protector.Protect(secret);

    public async Task<string> CallAsync(FormConnection connection, string method, string path, string? body, CancellationToken ct)
    {
        var root = new Uri(connection.BaseUrl + "/");
        path = path.Trim().TrimStart('/');
        if (!Uri.TryCreate(root, path, out var uri) || uri.Authority != root.Authority || uri.Scheme != root.Scheme || !uri.AbsolutePath.StartsWith(root.AbsolutePath, StringComparison.Ordinal))
            throw new DomainException($"مسیر «{path}» زیر آدرس «{connection.Title}» نیست.");
        using var request = new HttpRequestMessage(new HttpMethod(method), path.Length == 0 ? new Uri(connection.BaseUrl) : uri);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (connection.HeaderName is not null && connection.SecretData is not null)
        {
            string secret;
            try { secret = Protector.Unprotect(connection.SecretData); }
            catch (System.Security.Cryptography.CryptographicException) { throw new DomainException($"کلید محرمانه «{connection.Title}» روی این سرور باز نمی‌شود؛ دوباره واردش کنید."); }
            request.Headers.TryAddWithoutValidation(connection.HeaderName, secret);
        }
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[MaxResponse + 1];
            var length = 0;
            for (int read; length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), ct)) > 0;) length += read;
            if (length > MaxResponse) throw new DomainException($"پاسخ «{connection.Title}» بیش از حد بزرگ است.");
            var text = Encoding.UTF8.GetString(buffer, 0, length);
            if (!response.IsSuccessStatusCode) throw new DomainException($"«{connection.Title}» درخواست را نپذیرفت ({(int)response.StatusCode}){(text.Length is > 0 and < 300 ? $": {text}" : ".")}");
            return text;
        }
        catch (HttpRequestException) { throw new DomainException($"به «{connection.Title}» وصل نشد؛ آدرس و شبکه را بررسی کنید."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new DomainException($"«{connection.Title}» به‌موقع جواب نداد."); }
    }
}
