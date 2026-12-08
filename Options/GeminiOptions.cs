namespace KD_Restaurant.Options;
public sealed class GeminiOptions
{
    public bool Enabled { get; set; }
    public string ApiKey { get; set; }="";
    public string Model { get; set; }="gemini-3.5-flash-lite";
    public int ChatRequestsPerMinute { get; set; }=15;
    public int ConversationRequestsPerMinute { get; set; }=10;
}
