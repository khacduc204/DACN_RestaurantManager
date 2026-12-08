namespace KD_Restaurant.Options;
public sealed class BookingWorkflowOptions
{
    // Remains disabled until the separately approved application activation preflight.
    public bool SelfCancelEnabled { get; set; }
    public int? LegacyBookingHighWatermark { get; set; }
    public bool OutboxWorkerEnabled { get; set; }
    // Activation boundary: historical messages require separate operator review.
    private DateTime? outboxDispatchNotBeforeUtc;
    public DateTime? OutboxDispatchNotBeforeUtc
    {
        get => outboxDispatchNotBeforeUtc;
        // ConfigurationBinder's DateTime converter may turn an ISO Z value into
        // Local time. SQL datetime2 stores the UTC clock without a zone: normalize
        // before EF binds the parameter, rather than comparing the local clock.
        set => outboxDispatchNotBeforeUtc = value is DateTime boundary
            ? boundary.Kind == DateTimeKind.Local ? boundary.ToUniversalTime()
                : DateTime.SpecifyKind(boundary, DateTimeKind.Utc)
            : null;
    }
    public int MaxEmailAttempts { get; set; } = 3;
    public int EmailTimeoutSeconds { get; set; } = 30;
}
