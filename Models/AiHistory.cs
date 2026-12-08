namespace KD_Restaurant.Models;

public sealed class tblAiConversation
{
    public Guid Id { get; set; }=Guid.NewGuid();
    public int IdUser { get; set; }
    public string Title { get; set; }="Tư vấn KD Restaurant";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public bool IsArchived { get; set; }
    public byte[] RowVersion { get; set; }=[];
}
public sealed class tblAiMessage
{
    public long Id { get; set; }
    public Guid ConversationId { get; set; }
    public byte Role { get; set; } // 1 customer, 2 assistant; no executable provider payload
    public string Content { get; set; }="";
    public DateTime CreatedAtUtc { get; set; }
    public Guid? ClientRequestId { get; set; }
    public string? Model { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
}
public sealed class tblAiAction
{
    public Guid Id { get; set; }=Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public byte ActionType { get; set; }
    public string PayloadJson { get; set; }="{}";
    public byte Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public string? ResultReference { get; set; }
    public byte[] RowVersion { get; set; }=[];
}
