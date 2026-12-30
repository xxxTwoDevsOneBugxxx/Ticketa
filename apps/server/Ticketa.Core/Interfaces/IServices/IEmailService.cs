namespace Ticketa.Core.Interfaces.IServices
{
    public interface IEmailService
    {
        Task SendEmailAsync(string recipient, string subject, string htmlBody);

        Task SendEmailWithInlineImageAsync(
            string recipient, string subject, string htmlBody,
            byte[] imageBytes, string contentId, CancellationToken ct = default);
    }
}
