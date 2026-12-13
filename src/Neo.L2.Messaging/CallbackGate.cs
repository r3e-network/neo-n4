namespace Neo.L2.Messaging;

/// <summary>Serialize callers without letting a callback wait on its own operation.</summary>
/// <remarks>See doc.md §7.2 and §10.1. Keep scopes synchronous across calls into providers.</remarks>
internal sealed class CallbackGate(string name)
{
    private readonly Lock _lock = new();
    private readonly AsyncLocal<object?> _flow = new();
    private volatile object? _active;

    // A child task may outlive the callback. Only the current operation's
    // token can prevent entry, even if a later operation owns the same lock.
    internal bool InOperation => _lock.IsHeldByCurrentThread
        || (_active is { } active && ReferenceEquals(_flow.Value, active));

    internal Scope EnterScope()
    {
        if (InOperation)
            throw new InvalidOperationException($"Cannot reenter {name} from its own callback.");
        _lock.Enter();
        var token = new object();
        _flow.Value = token;
        _active = token;
        return new Scope(this, true);
    }

    // A synchronous callback may inspect status under its existing lock.
    // An async callback or a caller holding a downstream lock must never wait.
    internal Scope EnterLock(bool avoidWaiting = false)
    {
        if (avoidWaiting || InOperation)
        {
            if (!_lock.TryEnter())
                throw new InvalidOperationException($"A callback cannot wait for {name}. Read status after the operation returns.");
        }
        else _lock.Enter();
        return new Scope(this, false);
    }

    internal readonly ref struct Scope(CallbackGate owner, bool operation)
    {
        public void Dispose()
        {
            if (operation)
            {
                owner._active = null;
                owner._flow.Value = null;
            }
            owner._lock.Exit();
        }
    }
}
