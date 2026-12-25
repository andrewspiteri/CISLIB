using System.Runtime.CompilerServices;
using CIS.Security;
using CIS.Transactions;

namespace CIS.Operations;

// One context-wide admission across service instances, definitions and generic types.
// Later protection tiers cannot admit a new operation or reset prior admission.
internal static class OperationAdmission
{
    private static readonly ConditionalWeakTable<ILocalTransactionContext, Marker> Used = new();

    internal static void CheckBeforeExecute(ILocalTransactionContext context)
    {
        if (!Used.TryGetValue(context, out Marker? marker))
        {
            return;
        }

        lock (marker)
        {
            if (marker.ExistingProtection is not null || marker.ProtectionStarted)
            {
                throw new InvalidOperationException("An original context cannot execute another operation after entering protection participation.");
            }
        }
    }

    internal static void Enter(ILocalTransactionContext context)
    {
        Marker marker = Used.GetValue(context, static _ => new Marker());
        lock (marker)
        {
            if (marker.Executed || marker.ExistingProtection is not null || marker.ProtectionStarted)
            {
                throw new InvalidOperationException("A transaction context can admit only one durable operation or existing protection target.");
            }

            marker.Executed = true;
            marker.Executing = true;
        }
    }

    internal static void Exit(ILocalTransactionContext context, bool protectedOriginal = false)
    {
        Marker marker = Used.GetValue(context, static _ => new Marker());
        lock (marker)
        {
            marker.Executing = false;
            marker.ProtectionStarted |= protectedOriginal;
        }
    }

    internal static void RecordExecution(ILocalTransactionContext context, OperationReference reference, string databaseName,
        CapabilityTarget resource, OperationFingerprint fingerprint, bool prepared)
    {
        Marker marker = Used.GetValue(context, static _ => new Marker());
        lock (marker)
        {
            if (!marker.Executing || marker.Execution is not null)
            {
                throw new InvalidOperationException("Only the admitted original operation can record its observed reference.");
            }

            marker.Execution = new(reference, databaseName, resource, fingerprint, prepared);
        }
    }

    internal static bool TryReserveExistingProtection(ILocalTransactionContext context, AuthorizedProtectionChange change)
    {
        Marker marker = Used.GetValue(context, static _ => new Marker());
        lock (marker)
        {
            if (marker.Executed || marker.Expected is not null || marker.ExistingProtection is not null || marker.ProtectionStarted)
            {
                return false;
            }

            marker.ExistingProtection = change;
            return true;
        }
    }

    internal static bool TryEnterProtection(ILocalTransactionContext context, AuthorizedProtectionChange? existingProtection)
    {
        Marker marker = Used.GetValue(context, static _ => new Marker());
        lock (marker)
        {
            if (marker.Executing || marker.ProtectionStarted || (!marker.Executed && marker.Expected is not null)
                || !ReferenceEquals(marker.ExistingProtection, existingProtection))
            {
                return false;
            }

            marker.ProtectionStarted = true;
            return true;
        }
    }

    internal static ExecutionBinding? FindExecution(ILocalTransactionContext context, OperationReference reference)
    {
        if (!Used.TryGetValue(context, out Marker? marker))
        {
            return null;
        }

        lock (marker)
        {
            return !marker.Executing && marker.Execution is { } binding && ReferenceEquals(binding.Reference, reference)
                ? binding : null;
        }
    }

    internal static IDisposable ExpectBinding(ILocalTransactionContext context, OperationIdentity identity, CapabilityTarget target)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(target);
        Marker marker = Used.GetValue(context, static _ => new Marker());
        lock (marker)
        {
            if (marker.Executed || marker.ExistingProtection is not null || marker.ProtectionStarted || marker.Expected is not null)
            {
                throw new InvalidOperationException("Bind one expected durable identity/resource before the original context is admitted.");
            }

            var expected = new ExpectedBinding(identity, target);
            marker.Expected = expected;
            return new BindingScope(marker, expected);
        }
    }

    internal static void CheckBinding(ILocalTransactionContext context, OperationIdentity identity, CapabilityTarget target)
    {
        if (!Used.TryGetValue(context, out Marker? marker))
        {
            return;
        }

        ExpectedBinding? expected;
        lock (marker)
        {
            expected = marker.Expected;
        }

        if (expected is not null && (expected.Identity != identity || expected.Target != target))
        {
            MarkRollbackOnly(context, "operations.scope_binding_changed");
            throw new InvalidOperationException("The actual durable scope/resource differs from its original-context expected binding.");
        }
    }

    internal static void MarkRollbackOnly(ILocalTransactionContext context, string reason)
    {
        try
        {
            context.MarkRollbackOnly(reason);
        }
        catch
        {
            // A disposed or misused owner cannot replace the original participant fault.
        }
    }

    internal sealed record ExecutionBinding(OperationReference Reference, string DatabaseName, CapabilityTarget Resource,
        OperationFingerprint Fingerprint, bool Prepared);

    private sealed class Marker
    {
        internal bool Executed;
        internal bool Executing;
        internal ExpectedBinding? Expected;
        internal ExecutionBinding? Execution;
        internal AuthorizedProtectionChange? ExistingProtection;
        internal bool ProtectionStarted;
    }

    private sealed record ExpectedBinding(OperationIdentity Identity, CapabilityTarget Target);

    private sealed class BindingScope(Marker marker, ExpectedBinding expected) : IDisposable
    {
        private ExpectedBinding? expected = expected;

        public void Dispose()
        {
            ExpectedBinding? held = Interlocked.Exchange(ref expected, null);
            lock (marker)
            {
                if (held is not null && ReferenceEquals(marker.Expected, held))
                {
                    marker.Expected = null;
                }
            }
        }
    }
}
