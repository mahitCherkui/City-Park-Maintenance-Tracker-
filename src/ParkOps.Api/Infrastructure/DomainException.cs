namespace ParkOps.Api.Infrastructure;

/// <summary>An expected business-rule failure that maps cleanly onto an HTTP problem response.</summary>
public class DomainException(int statusCode, string title, string detail) : Exception(detail)
{
    public int StatusCode { get; } = statusCode;
    public string Title { get; } = title;

    public static DomainException NotFound(string what) =>
        new(StatusCodes.Status404NotFound, "Not found", $"{what} was not found.");

    public static DomainException Conflict(string detail) =>
        new(StatusCodes.Status409Conflict, "Conflict", detail);

    public static DomainException Forbidden(string detail) =>
        new(StatusCodes.Status403Forbidden, "Forbidden", detail);

    public static DomainException Invalid(string detail) =>
        new(StatusCodes.Status422UnprocessableEntity, "Unprocessable request", detail);
}
