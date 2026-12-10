using System.Collections.Concurrent;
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

/// <summary>Development sender: logs the message and stores it in <see cref="DevEmailOutbox"/>. Nothing leaves the process.</summary>
internal sealed class DevEmailSender(DevEmailOutbox outbox, ILogger<DevEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        outbox.Add(message);
        logger.LogInformation("DEV EMAIL to {To}: {Subject}\n{Body}", message.To, message.Subject, message.Body);
        return Task.CompletedTask;
    }
}
