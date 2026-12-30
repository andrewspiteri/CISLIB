namespace CIS.Messaging;

/// <summary>Opts one finite event route into bounded publisher rechecks after settling ordered heads.</summary>
/// <remarks>
/// Implement alongside <see cref="IMessagingStore"/> and <see cref="IMessageDeliveryExpiryStore"/> only
/// when the store reserves the oldest eligible head per ordering key and independently enforces that order
/// at admission. A committed confirmation can then expose a successor even when the last grant was partial.
/// The host still requires eligible backlog and a fresh capacity observation before each additional search.
/// This hint grants no publication authority and does not change owner, lease, retry or expiry checks.
/// An explicit <see cref="IMessagePublicationSchedule"/> retains control of partial grants.
/// </remarks>
/// <example>A store ordering account revisions can return its bound "account-events" route.
/// A separate completion route in the same store does not qualify.</example>
public interface IOrderedMessagePublicationStore
{
    /// <summary>Gets the exact, case-sensitive finite route alias, fixed for the lifetime of the store.</summary>
    string OrderedPublicationRoute
    {
        get;
    }
}
