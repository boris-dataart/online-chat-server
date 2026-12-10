using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Identity.Application;

internal sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Outbound mail. Only a development implementation exists for now.</summary>
internal interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>Keeps sent mail in memory so tests and developers can read it.</summary>
internal sealed class DevEmailOutbox
{
    private readonly ConcurrentQueue<EmailMessage> _messages = new();

    public IReadOnlyCollection<EmailMessage> Messages => [.. _messages];

    public void Add(EmailMessage message)
    {
        _messages.Enqueue(message);
        while (_messages.Count > 200)
        {
            _messages.TryDequeue(out _);
        }
    }
}

/// <summary>
/// Development sender: stores the message in <see cref="DevEmailOutbox"/>; nothing leaves the process.
/// The body (which holds the reset token) is logged only when <c>Identity:LogEmailBodies</c> is true, which
/// only appsettings.Development.json sets, so a production log never contains a usable reset link.
/// </summary>
internal sealed class DevEmailSender(DevEmailOutbox outbox, ILogger<DevEmailSender> logger, IConfiguration configuration) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        outbox.Add(message);
        if (configuration.GetValue<bool>("Identity:LogEmailBodies"))
        {
            logger.LogInformation("DEV EMAIL to {To}: {Subject}\n{Body}", message.To, message.Subject, message.Body);
        }
        else
        {
            logger.LogInformation("DEV EMAIL to {To}: {Subject} (body not logged)", message.To, message.Subject);
        }

        return Task.CompletedTask;
    }
}
