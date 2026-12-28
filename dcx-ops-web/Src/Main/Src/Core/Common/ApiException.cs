using System.Text.Json.Serialization;

namespace Main.Core.Common;

/// <summary>What is wrong with one field of a form.</summary>
/// <param name="Field">Inside what was sent, as "command.program" or "args[1].default"; "" for all of it. Null: somewhere else, see <paramref name="Where"/>.</param>
/// <param name="Where">For people: "services/web/start/docker".</param>
public sealed record FieldError(string? Field, string Where, string Message);

/// <param name="Problem">When it is one that the client can explain.</param>
/// <param name="Fields">For a form that was refused.</param>
/// <param name="UsedBy">For something that cannot be removed: what still needs it, as "projects/my-app/scripts/build".</param>
public sealed record ApiError(string Error, EProblem? Problem = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FieldError>? Fields { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? UsedBy { get; init; }
}

/// <summary>Throw from a service or controller to answer with this status and {"error": message}.</summary>
public class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public EProblem? Problem { get; init; }
    public IReadOnlyList<FieldError>? Fields { get; init; }
    public IReadOnlyList<string>? UsedBy { get; init; }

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
            await context.Response.WriteAsJsonAsync(new ApiError(e.Message, (e as ApiException)?.Problem) { Fields = (e as ApiException)?.Fields, UsedBy = (e as ApiException)?.UsedBy }, AppJson.Options);
        }
    }
}
