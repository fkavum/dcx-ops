namespace Main.Core.Common;

/// <param name="Problem">When it is one that the client can explain.</param>
public sealed record ApiError(string Error, EProblem? Problem = null);

/// <summary>Throw from a service or controller to answer with this status and {"error": message}.</summary>
public class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public EProblem? Problem { get; init; }

    public static ApiException BadRequest(string message) => new(StatusCodes.Status400BadRequest, message);
    public static ApiException NotFound(string message) => new(StatusCodes.Status404NotFound, message);
    public static ApiException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
}

public sealed class ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception e) when (!context.Response.HasStarted)
        {
            if (e is not ApiException)
            {
                logger.LogError(e, "{Method} {Path} failed", context.Request.Method, context.Request.Path);
            }

            context.Response.StatusCode = (e as ApiException)?.Status ?? StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new ApiError(e.Message, (e as ApiException)?.Problem), AppJson.Options);
        }
    }
}
