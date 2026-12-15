namespace TrashTenor.Api.Data;

public class DeviceProfile
{
    public Guid Id { get; set; }
    public int PersonId { get; set; }
    public string Version { get; set; } = "";
    public string? Endpoint { get; set; }
    public string? Auth { get; set; }
    public string? P256dh { get; set; }
    public bool Early { get; set; } = true;
    public bool Late { get; set; } = true;
    public bool Confirmations { get; set; } = true;
    public bool Chats { get; set; }
    public DateTime Expires { get; set; }
}

public class ChatRead
{
    public int PersonId { get; set; }
    public DateOnly Date { get; set; }
    public int Through { get; set; }
}

public class Delivery
{
    public Guid DeviceId { get; set; }
    public string Event { get; set; } = "";
    public DateOnly Date { get; set; }
    public string? Body { get; set; }
    public DateTime Until { get; set; }
    public DateTime Next { get; set; }
    public int Attempts { get; set; }
}
