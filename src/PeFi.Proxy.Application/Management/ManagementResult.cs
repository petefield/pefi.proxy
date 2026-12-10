namespace PeFi.Proxy.Application.Management;

public enum ManagementErrorKind
{
    BadRequest,
    Conflict,
    UnprocessableEntity,
    NotFound
}

public sealed record ManagementResult<T>(T? Value, ManagementErrorKind? ErrorKind, string? Error)
{
    public static ManagementResult<T> Success(T value)
        => new(value, null, null);

    public static ManagementResult<T> Failure(ManagementErrorKind errorKind, string error)
        => new(default, errorKind, error);
}
