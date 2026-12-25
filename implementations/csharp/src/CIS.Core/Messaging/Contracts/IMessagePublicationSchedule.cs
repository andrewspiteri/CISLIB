namespace CIS.Messaging;

/// <summary>Optionally schedules the hosted publisher before any broker credit or database work.</summary>
/// <remarks>Register one singleton per Messaging runtime. Reads must be local, nonblocking and thread-safe.
/// A due turn permits checking capacity only. The store must independently verify ownership, order, lease
/// and expiry on the original transaction. Omission retains the original pump and observation behaviour.</remarks>
/// <example>A passive executor returns null. A publisher returns its remaining delay, then zero when due.
/// A notification first records the pending search and then raises <see cref="Changed"/>.</example>
public interface IMessagePublicationSchedule
{
    /// <summary>Gets zero when due, a positive wait up to one second, or null while passive.
    /// The runtime rechecks passive state at least once per idle second. Reading must not consume a hint.</summary>
    TimeSpan? Delay
    {
        get;
    }

    /// <summary>Gets the fixed store health refresh interval, from ten milliseconds through one second.
    /// The runtime captures this once and observes independently even on passive hosts.</summary>
    TimeSpan ObservationInterval
    {
        get;
    }

    /// <summary>Requests a local recheck. Signals coalesce and cannot directly start an operation.</summary>
    event Action? Changed;
}
