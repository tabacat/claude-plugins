namespace Aiflow.Server.Auth;

/// <summary>Error body of the user API: <c>{"error": "&lt;code&gt;", "message": "&lt;text&gt;"}</c>.</summary>
public sealed record ApiError(string Error, string Message)
{
    public static IResult Result(int statusCode, string error, string message) =>
        Results.Json(new ApiError(error, message), statusCode: statusCode);

    public static Task WriteAsync(HttpContext context, int statusCode, string error, string message)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new ApiError(error, message));
    }
}
