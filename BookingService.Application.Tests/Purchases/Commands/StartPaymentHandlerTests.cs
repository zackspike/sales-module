using BookingService.Application.Abstractions;
using BookingService.Application.Purchases;
using BookingService.Application.Purchases.Commands;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Application.Tests.Purchases.Fakes;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Purchases;

namespace BookingService.Application.Tests.Purchases.Commands;

public class StartPaymentHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly TimeSpan SessionDuration = TimeSpan.FromMinutes(10);
    private const string VipZoneId = "zone_vip";

    // The default zone costs $50.00 (50_000 thousandths) and the VIP zone $5,000.00.
    private static readonly EventSeat GeneralSeat1 = EventSeat.CreateAvailable(EventId, "seat-g1", FakeEventCatalog.DefaultZoneId, "1", "A");
    private static readonly EventSeat GeneralSeat2 = EventSeat.CreateAvailable(EventId, "seat-g2", FakeEventCatalog.DefaultZoneId, "2", "A");
    private static readonly EventSeat VipSeat = EventSeat.CreateAvailable(EventId, "seat-v1", VipZoneId, "1", "B");

    [Fact]
    public async Task Token_from_init_is_stored_in_the_session_and_returned_with_the_session_deadline()
    {
        var seatIds = new[] { GeneralSeat1.Id, GeneralSeat2.Id };
        var session = SessionHolding(seatIds);
        var sessions = new FakePurchaseSessionStore(session);
        var payment = new FakePaymentGateway { InitResult = new(PaymentCallStatus.Succeeded, "pay_tok_abc") };

        var result = await Handler(sessions, payment).HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.Started, result.Status);
        Assert.Equal("pay_tok_abc", result.Payment!.Token);
        Assert.Equal(session.ExpiresAtUtc, result.Payment.ExpiresAtUtc);
        Assert.Equal("pay_tok_abc", session.PaymentToken);
        Assert.Equal(1, sessions.SaveCalls);

        Assert.Equal(1, payment.InitCalls);
        Assert.Equal(session.Id, payment.LastInitPurchaseId);
        Assert.Equal(session.ExpiresAtUtc, payment.LastInitExpiresAtUtc);
        Assert.Equal(seatIds, payment.LastInitEventSeatIds);
    }

    [Fact]
    public async Task Amount_sent_to_payment_is_the_total_of_every_held_seat()
    {
        var session = SessionHolding(GeneralSeat1.Id, GeneralSeat2.Id, VipSeat.Id);
        var payment = new FakePaymentGateway();

        var result = await Handler(new FakePurchaseSessionStore(session), payment)
            .HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.Started, result.Status);
        Assert.Equal(50_000 + 50_000 + 5_000_000, payment.LastInitAmount);
    }

    [Fact]
    public async Task Held_seat_missing_from_the_inventory_is_an_inconsistency_and_payment_is_not_called()
    {
        var session = SessionHolding(GeneralSeat1.Id, Guid.NewGuid());
        var payment = new FakePaymentGateway();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(new FakePurchaseSessionStore(session), payment).HandleAsync(new(session.Id), CancellationToken.None));

        Assert.Equal(0, payment.InitCalls);
    }

    [Fact]
    public async Task Unknown_event_is_an_inconsistency_and_payment_is_not_called()
    {
        var session = SessionHolding(GeneralSeat1.Id);
        var payment = new FakePaymentGateway();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(new FakePurchaseSessionStore(session), payment, catalog: new FakeEventCatalog())
                .HandleAsync(new(session.Id), CancellationToken.None));

        Assert.Equal(0, payment.InitCalls);
    }

    [Fact]
    public async Task Payment_is_asked_again_when_the_session_already_has_a_token()
    {
        // Booking cannot tell a VOID token from a valid one: /init decides (decisions 2 and 3).
        var session = SessionHolding(GeneralSeat1.Id);
        session.SetPaymentToken("pay_tok_voided");
        var payment = new FakePaymentGateway { InitResult = new(PaymentCallStatus.Succeeded, "pay_tok_new") };

        var result = await Handler(new FakePurchaseSessionStore(session), payment)
            .HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.Started, result.Status);
        Assert.Equal(1, payment.InitCalls);
        Assert.Equal("pay_tok_new", session.PaymentToken);
    }

    [Fact]
    public async Task Unknown_session_is_rejected_without_calling_payment()
    {
        var payment = new FakePaymentGateway();

        var result = await Handler(new FakePurchaseSessionStore(), payment)
            .HandleAsync(new(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.SessionExpired, result.Status);
        Assert.Equal(0, payment.InitCalls);
    }

    [Fact]
    public async Task Expired_session_frees_its_seats_without_calling_payment()
    {
        var seatId = Guid.NewGuid();
        var startedAtUtc = DateTime.UtcNow - SessionDuration - TimeSpan.FromMinutes(1);
        var session = PurchaseSession.Start(EventId, "Juan Perez", "juan.perez@example.com", startedAtUtc, SessionDuration);
        session.Hold(EventId, seatId, 3, startedAtUtc);
        var locks = new FakeEventSeatLockStore();
        locks.TryAcquire(seatId, session.Id.ToString(), SessionDuration);
        var payment = new FakePaymentGateway();

        var result = await Handler(new FakePurchaseSessionStore(session), payment, locks)
            .HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.SessionExpired, result.Status);
        Assert.Equal(0, payment.InitCalls);
        Assert.Empty(locks.Holders);
    }

    [Fact]
    public async Task Purchase_without_seats_is_rejected_without_calling_payment()
    {
        var session = SessionHolding();
        var sessions = new FakePurchaseSessionStore(session);
        var payment = new FakePaymentGateway();

        var result = await Handler(sessions, payment).HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.NoSeatsHeld, result.Status);
        Assert.Equal(0, payment.InitCalls);
        Assert.Equal(0, sessions.SaveCalls);
    }

    [Fact]
    public async Task Session_with_less_time_left_than_the_payment_margin_is_expired_without_calling_payment()
    {
        // 5 s left with a 10 s margin: "Pagar" would answer 401, so no token is handed out (decision 24).
        var startedAtUtc = DateTime.UtcNow - SessionDuration + TimeSpan.FromSeconds(5);
        var session = SessionHolding(startedAtUtc, GeneralSeat1.Id);
        var sessions = new FakePurchaseSessionStore(session);
        var payment = new FakePaymentGateway { InitResult = new(PaymentCallStatus.Succeeded, "pay_tok_abc") };

        var result = await Handler(sessions, payment, captureTimeout: TimeSpan.FromSeconds(10))
            .HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.SessionExpired, result.Status);
        Assert.Equal(0, payment.InitCalls);
        Assert.Null(session.PaymentToken);
        Assert.Equal(0, sessions.SaveCalls);
    }

    [Fact]
    public async Task Session_with_more_time_left_than_the_payment_margin_gets_its_token()
    {
        var startedAtUtc = DateTime.UtcNow - SessionDuration + TimeSpan.FromSeconds(30);
        var session = SessionHolding(startedAtUtc, GeneralSeat1.Id);
        var payment = new FakePaymentGateway { InitResult = new(PaymentCallStatus.Succeeded, "pay_tok_abc") };

        var result = await Handler(new FakePurchaseSessionStore(session), payment, captureTimeout: TimeSpan.FromSeconds(10))
            .HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.Started, result.Status);
        Assert.Equal(1, payment.InitCalls);
    }

    [Theory]
    [InlineData(PaymentCallStatus.Unavailable, StartPaymentStatus.PaymentUnavailable)]
    [InlineData(PaymentCallStatus.TimedOut, StartPaymentStatus.PaymentTimeout)]
    public async Task Payment_failure_stores_no_token(PaymentCallStatus initStatus, StartPaymentStatus expected)
    {
        var session = SessionHolding(GeneralSeat1.Id);
        var sessions = new FakePurchaseSessionStore(session);
        var payment = new FakePaymentGateway { InitResult = new(initStatus, null) };

        var result = await Handler(sessions, payment).HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Payment);
        Assert.Null(session.PaymentToken);
        Assert.Equal(0, sessions.SaveCalls);
    }

    [Fact]
    public async Task Success_without_a_token_is_treated_as_payment_unavailable()
    {
        var session = SessionHolding(GeneralSeat1.Id);
        var payment = new FakePaymentGateway { InitResult = new(PaymentCallStatus.Succeeded, " ") };

        var result = await Handler(new FakePurchaseSessionStore(session), payment)
            .HandleAsync(new(session.Id), CancellationToken.None);

        Assert.Equal(StartPaymentStatus.PaymentUnavailable, result.Status);
        Assert.Null(session.PaymentToken);
    }

    private static StartPaymentHandler Handler(
        FakePurchaseSessionStore sessions,
        FakePaymentGateway payment,
        FakeEventSeatLockStore? locks = null,
        TimeSpan? captureTimeout = null,
        FakeEventCatalog? catalog = null) =>
        new(
            sessions,
            locks ?? new FakeEventSeatLockStore(),
            catalog ?? new FakeEventCatalog().With(PricedEvent()),
            new FakeEventSeatRepository(GeneralSeat1, GeneralSeat2, VipSeat),
            payment,
            new PaymentOptions { CaptureTimeout = captureTimeout ?? TimeSpan.FromSeconds(10) });

    private static Event PricedEvent()
    {
        var onSale = FakeEventCatalog.OnSale(EventId, DateTime.UtcNow);
        return onSale with { Zones = [.. onSale.Zones, new EventZone(VipZoneId, "VIP", 5_000_000)] };
    }

    private static PurchaseSession SessionHolding(params Guid[] eventSeatIds) =>
        SessionHolding(DateTime.UtcNow, eventSeatIds);

    private static PurchaseSession SessionHolding(DateTime startedAtUtc, params Guid[] eventSeatIds)
    {
        var session = PurchaseSession.Start(EventId, "Juan Perez", "juan.perez@example.com", startedAtUtc, SessionDuration);
        foreach (var eventSeatId in eventSeatIds)
        {
            session.Hold(EventId, eventSeatId, 3, startedAtUtc);
        }

        return session;
    }
}
