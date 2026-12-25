# Agent Instructions

## Fix bugs where they belong

Fix a bug in the type that owns the behaviour. If that would break another caller, treat that caller as a second bug and raise it; don't move the fix. Test the owning type directly, not only the caller that showed the problem.

For example, a logger provider that disposes its `ExceptionlessClient` leaked that client's queue timer. The fix belongs in `ExceptionlessClient.Dispose()`, not in the provider, even though hosts also dispose the shared `ExceptionlessClient.Default`. That is a separate bug.
