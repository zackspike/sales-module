using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BookingService.Api.Middleware;

/// <summary>
/// Global middleware to intercept unhandled exceptions and return consistent JSON error responses.
/// </summary>
public sealed class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public GlobalExceptionMiddleware(
        RequestDelegate _next,
        ILogger<GlobalExceptionMiddleware> logger,
        IHostEnvironment environment)
    {
        this._next = _next;
        _logger = logger;
        _environment = environment;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception occurred during request execution: {Path}", context.Request.Path);
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        context.Response.ContentType = "application/json";

        var (httpStatus, statusCode, message) = exception switch
        {
            BadHttpRequestException =>
                (HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed, exception.Message),
            KeyNotFoundException =>
                // TODO(T7): no layer throws KeyNotFoundException today; the original generic 404 is kept.
                // RESOURCE_NOT_FOUND is not in the contract catalog. If this exception is ever thrown it is
                // probably a server bug: consider removing this branch so it falls through to 500 INTERNAL_ERROR.
                (HttpStatusCode.NotFound, ErrorCodes.ResourceNotFound, "The requested resource was not found."),
            ArgumentException =>
                (HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed, exception.Message),
            _ =>
                (HttpStatusCode.InternalServerError, ErrorCodes.InternalError, "An unexpected internal server error occurred.")
        };

        context.Response.StatusCode = (int)httpStatus;

        var response = new ErrorResponse
        {
            StatusCode = statusCode,
            Message = message,
            Details = _environment.IsDevelopment() ? exception.ToString() : null,
            TraceId = context.TraceIdentifier
        };

        var json = JsonSerializer.Serialize(response, JsonOptions);
        await context.Response.WriteAsync(json);
    }
}
