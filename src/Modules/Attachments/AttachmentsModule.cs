using ChatServer.Modules.Attachments.Application;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Attachments;

/// <summary>Attachments: upload/download metadata and local-disk bytes. Owns schema <c>attachments</c>.</summary>
public static class AttachmentsModule
{
    public static IServiceCollection AddAttachmentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AttachmentStorageOptions>()
            .Bind(configuration.GetSection(AttachmentStorageOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AttachmentStorageOptions>, AttachmentStorageOptionsValidator>();

        services.AddModuleDbContext<AttachmentsDbContext>(ModuleSchemas.Attachments);
        services.AddModuleInbox<AttachmentsDbContext>(configuration); // retention of its inbox markers (ADR-0023)
        services.AddSingleton<IAttachmentFileStore, LocalDiskAttachmentStore>();
        services.AddScoped<AttachmentAccessGuard>();
        services.AddScoped<UploadService>();
        services.AddScoped<IAttachmentCatalog, AttachmentCatalog>();
        services.AddScoped<IIntegrationEventHandler<MessageAttachmentsClaimed>, MessageAttachmentsClaimedHandler>();
        services.AddScoped<IIntegrationEventHandler<ConversationDeleted>, ConversationDeletedHandler>();
        // No background deletion: an upload, sent or not, is removed only with its room's conversation (spec §5, INV-101, ADR-0035).
        return services;
    }
}
