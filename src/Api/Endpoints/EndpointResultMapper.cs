using PeFi.Proxy.Application.Management;

namespace PeFi.Proxy.Api.Endpoints;

internal static class EndpointResultMapper
{
    public static IResult ToHttpResult<T>(
        this ManagementResult<T> result,
        Func<T, IResult> onSuccess)
    {
        if (result.ErrorKind is null)
            return onSuccess(result.Value!);

        var error = new { error = result.Error };
        return result.ErrorKind.Value switch
        {
            ManagementErrorKind.BadRequest => Results.BadRequest(error),
            ManagementErrorKind.Conflict => Results.Conflict(error),
            ManagementErrorKind.UnprocessableEntity => Results.UnprocessableEntity(error),
            ManagementErrorKind.NotFound => Results.NotFound(error),
            _ => throw new InvalidOperationException($"Unsupported management error kind '{result.ErrorKind}'.")
        };
    }
}
