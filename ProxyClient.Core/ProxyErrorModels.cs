namespace ProxyClient.Core;

public enum ProxyErrorCategory
{
    ConnectionTimeout,
    AuthenticationRequired,
    EndpointUnreachable,
    TunnelLost,
    BridgeFailure,
    InvalidConfiguration,
    ConnectionFailed,
    Unknown
}

public sealed record ProxyRuntimeErrorInfo(
    ProxyErrorCategory Category,
    string Component,
    string Phase,
    string Message,
    DateTime TimestampUtc,
    Exception? Exception = null)
{
    public string ExceptionType => Exception?.GetType().Name ?? "None";

    public string ExceptionDetails => Exception?.ToString() ?? string.Empty;

    public static ProxyRuntimeErrorInfo Create(
        ProxyErrorCategory category,
        string component,
        string phase,
        Exception exception,
        string? overrideMessage = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return new ProxyRuntimeErrorInfo(
            category,
            component,
            phase,
            overrideMessage ?? exception.Message,
            DateTime.UtcNow,
            exception);
    }
}

public sealed record ProxyRuntimeLogEntry(
    DateTime TimestampUtc,
    string Component,
    string Phase,
    string Message,
    string? ExceptionType = null,
    string? ExceptionDetails = null)
{
    public static ProxyRuntimeLogEntry Create(
        string component,
        string phase,
        string message,
        Exception? exception = null)
    {
        return new ProxyRuntimeLogEntry(
            DateTime.UtcNow,
            component,
            phase,
            message,
            exception?.GetType().Name,
            exception?.ToString());
    }
}
