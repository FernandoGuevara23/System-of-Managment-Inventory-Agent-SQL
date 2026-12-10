using Microsoft.Extensions.Caching.Memory;
using TRG2._0_VNET.DTOs.Agente;


namespace TRG2._0_VNET.Services.Agente;

public class ConversationMemoryService : IDisposable
{
    private readonly MemoryCache _cache =
        new(new MemoryCacheOptions
        {
            SizeLimit = 1000
        });

    private static string BuildKey(
        string userId,
        Guid conversationId)
    {
        return $"agent:{userId}:{conversationId:N}";
    }

    public ConversationContextDto? Get(
        string userId,
        Guid conversationId)
    {
        return _cache.Get<ConversationContextDto>(
            BuildKey(userId, conversationId)
        );
    }

    public void Save(
        string userId,
        Guid conversationId,
        ConversationContextDto context)
    {
        var options = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow =
                TimeSpan.FromMinutes(20),

            Size = 1
        };

        _cache.Set(
            BuildKey(userId, conversationId),
            context,
            options
        );
    }

    public void Clear(
        string userId,
        Guid conversationId)
    {
        _cache.Remove(
            BuildKey(userId, conversationId)
        );
    }

    public void Dispose()
    {
        _cache.Dispose();
    }
}