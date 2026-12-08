namespace KD_Restaurant.Services;

public sealed record BookingSelfCancelDecision(string Code, string? Message)
{
    public bool Allowed => Code == "ALLOWED";
}

public sealed class BookingSelfCancelDeniedException(BookingSelfCancelDecision decision)
    : InvalidOperationException(decision.Message)
{
    public string Code => decision.Code;
}
