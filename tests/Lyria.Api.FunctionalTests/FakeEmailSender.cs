using System.Collections.Concurrent;
using Lyria.Application.Abstractions.Notifications;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Doble del remitente de correo para las pruebas funcionales.
/// </summary>
/// <remarks>
/// Se registra únicamente en el host de pruebas y sustituye al adaptador SMTP: ninguna
/// prueba envía correo real ni necesita configuración SMTP. Conserva el código enviado
/// para que las pruebas puedan confirmarlo, algo que la API nunca expone.
/// </remarks>
internal sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<SentEmail> _sentEmails = new();

    /// <summary>
    /// Cuando se establece, el envío falla. Simula un problema del proveedor.
    /// </summary>
    public Exception? FailureToThrow { get; set; }

    public IReadOnlyCollection<SentEmail> SentEmails => [.. _sentEmails];

    /// <summary>
    /// Último código enviado a la dirección indicada, o <c>null</c> si no se envió ninguno.
    /// </summary>
    public string? LastCodeFor(string recipientEmail) =>
        _sentEmails
            .Where(e => string.Equals(
                e.RecipientEmail, recipientEmail, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.VerificationCode)
            .LastOrDefault();

    public Task SendEmailVerificationCodeAsync(
        string recipientEmail,
        string recipientName,
        string verificationCode,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        if (FailureToThrow is not null)
        {
            return Task.FromException(FailureToThrow);
        }

        _sentEmails.Enqueue(new SentEmail(
            recipientEmail, recipientName, verificationCode, expiresAtUtc));

        return Task.CompletedTask;
    }

    private readonly ConcurrentQueue<SentEmail> _changeCodes = new();
    private readonly ConcurrentQueue<SentNotice> _notices = new();

    /// <summary>Cuando se establece, el aviso al correo anterior falla.</summary>
    public Exception? NoticeFailureToThrow { get; set; }

    public IReadOnlyCollection<SentEmail> ChangeCodes => [.. _changeCodes];

    public IReadOnlyCollection<SentNotice> Notices => [.. _notices];

    public Task SendEmailChangeCodeAsync(
        string newEmail,
        string recipientName,
        string code,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        if (FailureToThrow is not null)
        {
            return Task.FromException(FailureToThrow);
        }

        _changeCodes.Enqueue(new SentEmail(newEmail, recipientName, code, expiresAtUtc));

        return Task.CompletedTask;
    }

    public Task SendEmailChangedNoticeAsync(
        string previousEmail,
        string recipientName,
        string maskedNewEmail,
        CancellationToken cancellationToken)
    {
        if (NoticeFailureToThrow is not null)
        {
            return Task.FromException(NoticeFailureToThrow);
        }

        _notices.Enqueue(new SentNotice(previousEmail, recipientName, maskedNewEmail));

        return Task.CompletedTask;
    }

    private readonly ConcurrentQueue<SentNotice> _requestNotices = new();

    /// <summary>Cuando se establece, el aviso preventivo al correo actual falla.</summary>
    public Exception? RequestNoticeFailureToThrow { get; set; }

    public IReadOnlyCollection<SentNotice> RequestNotices => [.. _requestNotices];

    public Task SendEmailChangeRequestedNoticeAsync(
        string currentEmail,
        string recipientName,
        string maskedNewEmail,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        if (RequestNoticeFailureToThrow is not null)
        {
            return Task.FromException(RequestNoticeFailureToThrow);
        }

        _requestNotices.Enqueue(new SentNotice(currentEmail, recipientName, maskedNewEmail));

        return Task.CompletedTask;
    }

    private readonly ConcurrentQueue<SentEmail> _resetCodes = new();
    private readonly ConcurrentQueue<SentNotice> _resetNotices = new();

    /// <summary>Cuando se establece, el aviso posterior al restablecimiento falla.</summary>
    public Exception? ResetNoticeFailureToThrow { get; set; }

    public IReadOnlyCollection<SentEmail> ResetCodes => [.. _resetCodes];

    public IReadOnlyCollection<SentNotice> ResetNotices => [.. _resetNotices];

    public Task SendPasswordResetCodeAsync(
        string recipientEmail,
        string recipientName,
        string code,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        if (FailureToThrow is not null)
        {
            return Task.FromException(FailureToThrow);
        }

        _resetCodes.Enqueue(new SentEmail(recipientEmail, recipientName, code, expiresAtUtc));

        return Task.CompletedTask;
    }

    public Task SendPasswordResetNoticeAsync(
        string recipientEmail,
        string recipientName,
        CancellationToken cancellationToken)
    {
        if (ResetNoticeFailureToThrow is not null)
        {
            return Task.FromException(ResetNoticeFailureToThrow);
        }

        _resetNotices.Enqueue(new SentNotice(recipientEmail, recipientName, string.Empty));

        return Task.CompletedTask;
    }

    internal sealed record SentEmail(
        string RecipientEmail,
        string RecipientName,
        string VerificationCode,
        DateTime ExpiresAtUtc);

    internal sealed record SentNotice(string RecipientEmail, string RecipientName, string MaskedNewEmail);
}
