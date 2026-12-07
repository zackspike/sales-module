using System.Diagnostics;
using BookingService.Api.Contracts;
using BookingService.Api.Middleware;
using BookingService.Application.EventSeats.Queries;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Application.Purchases.Commands;
using Microsoft.AspNetCore.Mvc;

namespace BookingService.Api.Endpoints;

/// <summary>
/// HTTP surface of the seat use cases. Each endpoint only binds input, calls its handler
/// and maps the outcome to a status code. Holding and releasing a seat belong to the purchase
/// identified by the purchase cookie.
/// </summary>
public static class TicketEndpoints
{
    public static IEndpointRouteBuilder MapTicketEndpoints(this IEndpointRouteBuilder app)
    {
        var tickets = app.MapGroup("/events/{eventId:guid}/tickets").WithTags("Tickets");

        tickets.MapGet("/", GetEventSeats)
            .WithName("GetEventSeats")
            .WithSummary("List the seats of an event")
            .WithDescription("Returns all seats of the specified event with their status: 'Available', 'Reserved' (locked by a buyer) or 'Sold'.")
            .Produces<IReadOnlyList<EventSeatAvailability>>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);

        tickets.MapGet("/{ticketId:guid}/availability", CheckTicketAvailability)
            .WithName("CheckTicketAvailability")
            .WithSummary("Check seat availability")
            .WithDescription("Checks whether a specific seat in an event is available, reserved or sold.")
            .Produces<EventSeatAvailability>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);

        tickets.MapPost("/{ticketId:guid}/reserve", ReserveSeat)
            .WithName("ReserveSeat")
            .WithSummary("Hold an event seat")
            .WithDescription("Holds one seat for the purchase identified by the purchase cookie. The hold expires with the purchase session: holding a seat never extends it. Holding a seat the purchase already holds is safe and returns 200 again. Without a body.")
            .Produces<SeatReservationResponse>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError);

        tickets.MapPost("/{ticketId:guid}/release", ReleaseSeat)
            .WithName("ReleaseSeat")
            .WithSummary("Release a held seat")
            .WithDescription("Releases a seat held by the purchase identified by the purchase cookie so other buyers can take it. Releasing a seat the purchase does not hold also returns 204, so repeating the request is safe. Without a body.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ErrorResponse>(StatusCodes.Status500InternalServerError);

        app.MapGet("/tickets/{ticketCode}", GetTicketByCode)
            .WithTags("Tickets")
            .WithName("GetTicketByCode")
            .WithSummary("Get an issued ticket")
            .WithDescription("Returns the ticket with the given code, e.g. to show it again after the purchase.")
            .Produces<TicketDetailsResponse>(StatusCodes.Status200OK)
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound);

        return app;
    }

    /// <summary>
    /// Retrieves an issued ticket by its code.
    /// </summary>
    /// <param name="ticketCode">The ticket code returned by the purchase (e.g., 'TK-...').</param>
    /// <param name="handler">Application query handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">Ticket successfully retrieved.</response>
    /// <response code="404">TICKET_NOT_FOUND: no ticket has that code.</response>
    private static async Task<IResult> GetTicketByCode(
        string ticketCode,
        [FromServices] GetTicketByCodeHandler handler,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(new GetTicketByCodeQuery(ticketCode), cancellationToken) is { } ticket
            ? Results.Ok(TicketDetailsResponse.From(ticket))
            : ApiErrors.TicketNotFound(ticketCode);

    /// <summary>
    /// Retrieves all seats of the specified event with their status.
    /// </summary>
    /// <param name="eventId">The unique identifier of the event.</param>
    /// <param name="handler">Application query handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">List of seats with their status successfully retrieved.</response>
    /// <response code="404">EVENT_NOT_FOUND: the event was not found.</response>
    private static async Task<IResult> GetEventSeats(
        Guid eventId,
        [FromServices] GetEventSeatsHandler handler,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(new GetEventSeatsQuery(eventId), cancellationToken) is { } seats
            ? Results.Ok(seats)
            : ApiErrors.EventNotFound(eventId);

    /// <summary>
    /// Checks the current availability of a specific seat in an event.
    /// </summary>
    /// <param name="eventId">The unique identifier of the event.</param>
    /// <param name="ticketId">The unique identifier of the ticket (seat).</param>
    /// <param name="handler">Application query handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">Seat availability status successfully retrieved.</response>
    /// <response code="404">SEAT_NOT_FOUND: the event or the seat was not found (the query cannot tell which).</response>
    private static async Task<IResult> CheckTicketAvailability(
        Guid eventId,
        Guid ticketId,
        [FromServices] GetEventSeatAvailabilityHandler handler,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(new GetEventSeatAvailabilityQuery(eventId, ticketId), cancellationToken) is { } seat
            ? Results.Ok(seat)
            : ApiErrors.SeatNotFound(eventId, ticketId);

    /// <summary>
    /// Holds a specific seat for the purchase of the cookie, until the end of the session.
    /// </summary>
    /// <param name="eventId">The unique identifier of the event.</param>
    /// <param name="ticketId">The unique identifier of the ticket (seat) to hold.</param>
    /// <param name="httpRequest">Carries the purchase cookie.</param>
    /// <param name="handler">Application command handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="200">Seat held (or already held by this purchase).</response>
    /// <response code="400">VALIDATION_FAILED: the event is not the one of the purchase.</response>
    /// <response code="401">SESSION_EXPIRED: no cookie or the session expired.</response>
    /// <response code="404">EVENT_NOT_FOUND or SEAT_NOT_FOUND.</response>
    /// <response code="409">SALES_NOT_OPEN, SALES_CLOSED, SEAT_ALREADY_SOLD, SEAT_HELD_BY_ANOTHER_PURCHASE, SEAT_LIMIT_REACHED or SESSION_CONFLICT.</response>
    /// <response code="500">Unhandled server error captured by global exception middleware.</response>
    private static async Task<IResult> ReserveSeat(
        Guid eventId,
        Guid ticketId,
        HttpRequest httpRequest,
        [FromServices] HoldSeatHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new HoldSeatCommand(PurchaseCookie.ReadPurchaseId(httpRequest), eventId, ticketId),
            cancellationToken);

        return result.Status switch
        {
            HoldSeatStatus.Held => Results.Ok(SeatReservationResponse.From(result.Seat!)),
            HoldSeatStatus.Invalid => ApiErrors.Validation(result.Errors),
            HoldSeatStatus.SessionExpired => ApiErrors.SessionExpired(),
            HoldSeatStatus.EventNotFound => ApiErrors.EventNotFound(eventId),
            HoldSeatStatus.SalesNotOpen => ApiErrors.SalesNotOpen(),
            HoldSeatStatus.SalesClosed => ApiErrors.SalesClosed(),
            HoldSeatStatus.EventSeatNotFound => ApiErrors.SeatNotFound(eventId, ticketId),
            HoldSeatStatus.AlreadySold => ApiErrors.SeatAlreadySold(),
            HoldSeatStatus.HeldByAnotherPurchase => ApiErrors.SeatHeldByAnotherPurchase(),
            HoldSeatStatus.SeatLimitReached => ApiErrors.SeatLimitReached(),
            HoldSeatStatus.SessionConflict => ApiErrors.SessionConflict(),
            _ => throw new UnreachableException($"Unhandled hold status '{result.Status}'.")
        };
    }

    /// <summary>
    /// Releases a seat held by the purchase of the cookie.
    /// </summary>
    /// <param name="eventId">The unique identifier of the event.</param>
    /// <param name="ticketId">The unique identifier of the ticket (seat) to release.</param>
    /// <param name="httpRequest">Carries the purchase cookie.</param>
    /// <param name="handler">Application command handler.</param>
    /// <param name="cancellationToken">Token cancelled when the HTTP request is aborted.</param>
    /// <response code="204">The purchase no longer holds the seat.</response>
    /// <response code="401">SESSION_EXPIRED: no cookie or the session expired.</response>
    /// <response code="404">EVENT_NOT_FOUND or SEAT_NOT_FOUND.</response>
    /// <response code="409">SEAT_ALREADY_SOLD, SEAT_HELD_BY_ANOTHER_PURCHASE or SESSION_CONFLICT.</response>
    /// <response code="500">Unhandled server error captured by global exception middleware.</response>
    private static async Task<IResult> ReleaseSeat(
        Guid eventId,
        Guid ticketId,
        HttpRequest httpRequest,
        [FromServices] ReleaseHeldSeatHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(
            new ReleaseHeldSeatCommand(PurchaseCookie.ReadPurchaseId(httpRequest), eventId, ticketId),
            cancellationToken);

        return result.Status switch
        {
            ReleaseHeldSeatStatus.Released => Results.NoContent(),
            ReleaseHeldSeatStatus.SessionExpired => ApiErrors.SessionExpired(),
            ReleaseHeldSeatStatus.EventNotFound => ApiErrors.EventNotFound(eventId),
            ReleaseHeldSeatStatus.EventSeatNotFound => ApiErrors.SeatNotFound(eventId, ticketId),
            ReleaseHeldSeatStatus.AlreadySold => ApiErrors.SeatAlreadySold(),
            ReleaseHeldSeatStatus.HeldByAnotherPurchase => ApiErrors.SeatHeldByAnotherPurchase(),
            ReleaseHeldSeatStatus.SessionConflict => ApiErrors.SessionConflict(),
            _ => throw new UnreachableException($"Unhandled release status '{result.Status}'.")
        };
    }
}
