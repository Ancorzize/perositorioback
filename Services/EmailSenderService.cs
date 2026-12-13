using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PortafolioApi.Data;
using PortafolioApi.Models;

namespace PortafolioApi.Services;

public class EmailSenderService : IEmailSenderService
{
    private const string DefaultSmtpHost = "smtp.gmail.com";
    private const int DefaultSmtpPort = 587;

    private readonly PortafolioDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly ILogger<EmailSenderService> _logger;

    public EmailSenderService(
        PortafolioDbContext context,
        IConfiguration configuration,
        ILogger<EmailSenderService> logger)
    {
        _context = context;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<JobLead> SendLeadEmailAsync(JobLead lead, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lead);

        if (string.IsNullOrWhiteSpace(lead.ContactEmail))
        {
            throw new InvalidOperationException("El lead no tiene un correo de contacto (ContactEmail) para enviar el mensaje.");
        }

        if (!MailAddress.TryCreate(lead.ContactEmail.Trim(), out var recipientAddress))
        {
            throw new InvalidOperationException($"El correo de contacto '{lead.ContactEmail}' no tiene un formato válido.");
        }

        if (string.IsNullOrWhiteSpace(lead.DraftSubject) || string.IsNullOrWhiteSpace(lead.DraftEmailBody))
        {
            throw new InvalidOperationException("El borrador del correo (asunto y cuerpo) no puede estar vacío.");
        }

        var smtpEmail = _configuration["Smtp:Email"]?.Trim();
        var smtpAppPassword = _configuration["Smtp:AppPassword"]?.Trim();
        var smtpDisplayName = _configuration["Smtp:DisplayName"]?.Trim();

        if (string.IsNullOrWhiteSpace(smtpEmail) || string.IsNullOrWhiteSpace(smtpAppPassword))
        {
            throw new InvalidOperationException("Faltan las credenciales SMTP ('Smtp:Email' y 'Smtp:AppPassword') en la configuración.");
        }

        var fromAddress = string.IsNullOrWhiteSpace(smtpDisplayName)
            ? new MailAddress(smtpEmail)
            : new MailAddress(smtpEmail, smtpDisplayName, Encoding.UTF8);

        using var mailMessage = new MailMessage
        {
            From = fromAddress,
            Subject = lead.DraftSubject.Trim(),
            Body = lead.DraftEmailBody.Trim(),
            IsBodyHtml = false,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8
        };

        mailMessage.To.Add(recipientAddress);

        using var smtpClient = new SmtpClient(DefaultSmtpHost, DefaultSmtpPort)
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Credentials = new NetworkCredential(smtpEmail, smtpAppPassword),
            Timeout = 20000
        };

        await smtpClient.SendMailAsync(mailMessage, cancellationToken);

        lead.Status = JobLeadStatus.Sent;
        lead.SentAt = DateTime.UtcNow;

        if (_context.Entry(lead).State == EntityState.Detached)
        {
            _context.JobLeads.Attach(lead);
        }

        _context.Entry(lead).Property(x => x.Status).IsModified = true;
        _context.Entry(lead).Property(x => x.SentAt).IsModified = true;

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Correo de LeadHunter enviado correctamente para el lead {LeadId} ({Company}).",
            lead.Id,
            lead.Company);

        return lead;
    }
}
