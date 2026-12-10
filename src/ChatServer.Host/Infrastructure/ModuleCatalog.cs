using System.Reflection;
using ChatServer.Modules.Attachments;
using ChatServer.Modules.Identity;
using ChatServer.Modules.Messaging;
using ChatServer.Modules.Presence;
using ChatServer.Modules.Rooms;
using ChatServer.Modules.Social;

namespace ChatServer.Host.Infrastructure;

/// <summary>The fixed list of module assemblies. Tests use it to iterate modules.</summary>
public static class ModuleCatalog
{
    public static IReadOnlyList<Assembly> ModuleAssemblies { get; } =
    [
        typeof(IdentityModule).Assembly,
        typeof(SocialModule).Assembly,
        typeof(RoomsModule).Assembly,
        typeof(MessagingModule).Assembly,
        typeof(AttachmentsModule).Assembly,
        typeof(PresenceModule).Assembly,
    ];

    internal static Assembly[] EndpointAssemblies => [.. ModuleAssemblies];
}
