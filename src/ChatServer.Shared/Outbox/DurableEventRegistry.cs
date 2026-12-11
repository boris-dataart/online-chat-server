using System.Reflection;
using System.Text.Json;
using ChatServer.Shared.Events;

namespace ChatServer.Shared.Outbox;

/// <summary>Maps the stored type name back to the CLR event type, and (de)serializes payloads.</summary>
public sealed class DurableEventRegistry
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, Type> _types = typeof(IDurableIntegrationEvent).Assembly
        .GetTypes()
        .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IDurableIntegrationEvent).IsAssignableFrom(t))
        .ToDictionary(t => t.Name, StringComparer.Ordinal);

    public IReadOnlyCollection<Type> Types => _types.Values;

    public Type? Resolve(string name) => _types.GetValueOrDefault(name);

    public static string NameOf(Type type) => type.Name;

    public static string Serialize<TEvent>(TEvent integrationEvent)
        where TEvent : IDurableIntegrationEvent
        => JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), Json);

    public static IIntegrationEvent? Deserialize(Type type, string payload)
        => (IIntegrationEvent?)JsonSerializer.Deserialize(payload, type, Json);

    internal static MethodInfo HandleMethod(Type eventType)
        => typeof(IIntegrationEventHandler<>).MakeGenericType(eventType).GetMethod(nameof(IIntegrationEventHandler<IIntegrationEvent>.HandleAsync))!;
}
