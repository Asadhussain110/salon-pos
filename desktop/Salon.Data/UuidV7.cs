namespace Salon.Data;

/// <summary>RFC 9562 UUIDv7 generation for client-created ids (SYN-02).</summary>
public static class UuidV7
{
    public static Guid NewGuid() => Guid.CreateVersion7();
}
