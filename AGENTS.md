# Booking Service - Agent Instructions

## Project

BookingService is a .NET application following Domain-Driven Design
and Clean Architecture principles.

The solution is divided into four projects plus one xUnit test project per tested layer:

- `BookingService.Api`
- `BookingService.Application`
- `BookingService.Domain`
- `BookingService.Infrastructure` (EF Core + PostgreSQL, migrations in `Migrations/`; Redis seat locks, idempotency and cache; `ticketSold` outbox and its Kafka relay in `Messaging/`)
- `BookingService.Domain.Tests` (references only Domain)
- `BookingService.Application.Tests` (references only Application)
- `BookingService.Infrastructure.Tests` (references Infrastructure; includes PostgreSQL/Redis/Kafka integration tests)

Other relevant paths:

- `docker-compose.yml`: local PostgreSQL (host port 5433), Redis (host port 6381) and Kafka (single KRaft node like production, `localhost:9092`).
- `scripts/`: `bump.sh` (version tag) and `changelog.sh` (release notes).
- `.github/workflows/`: `validation.yml` (PR lint + tests) and `release.yml` (tag release).

## Commands

Requires the .NET 10 SDK and Docker.

| Purpose | Command |
|---|---|
| Restore local tools | `dotnet tool restore` |
| Build | `dotnet build` |
| Lint | `dotnet format --verify-no-changes` |
| Test | `dotnet test` |
| Start PostgreSQL, Redis and Kafka | `docker compose up -d` |
| Apply migrations | `dotnet ef database update --project BookingService.Infrastructure --startup-project BookingService.Api` |
| Add a migration | `dotnet ef migrations add <Name> --project BookingService.Infrastructure --startup-project BookingService.Api` |
| Run API | `dotnet run --project BookingService.Api` |

PostgreSQL integration tests require Docker: `PostgresFixture` starts a disposable container with
Testcontainers, migrates it and removes it afterwards; they never use `ConnectionStrings__DefaultConnection`.
Redis integration tests are skipped unless `ConnectionStrings__Redis` is set (e.g. `localhost:6381`).
Kafka integration tests start their own Testcontainers broker. The outbox relay runs only when
`ConnectionStrings__Kafka` (the bootstrap servers, e.g. `localhost:9092`; in production the broker's
`bootstrapServers` output) is set along with PostgreSQL; it publishes each message to the topic
`Kafka:TopicPrefix` + type (default `booking.ticketSold`), keyed by event id so the sales of one event stay in
order (in commit order, which can differ from `soldAt`). With several instances only the one holding a PostgreSQL
advisory lock publishes in each cycle, so that order holds. A message counts as published once the broker confirms
it (`acks=all`); consumers that subscribe later still read it from the topic. The Kafka timestamp is the publication
time, not `occurredAt`, so a late backlog is not removed early by topic retention.
Besides `messageId`, `type` and `content-type`, each message carries the W3C `traceparent` (and `tracestate` when
present) of the relay's producer span, which continues the purchase's trace; a consumer that extracts them joins it.
With the same `ConnectionStrings__Kafka` and PostgreSQL, Booking also consumes EventService's `events.lifecycle`
(group `booking-service`, `EventLifecycle:Topic`/`GroupId`) into its `events` table, and then
`EventService:BaseUrl` is required: the API does not start without it. Each message carries the full event and is
an upsert that drops a `version` lower or equal to the stored one, handled in a consumer span that continues the
producer's trace from the message's `traceparent` header (a new trace without it). On the group's first start, or when the 7-day
retention removed messages it never read, the published events are loaded from `GET /api/v1/events` first. A
message that cannot be read is logged and skipped. As EventService's contract asks, the load is retried only on a
timeout, `429` or `503` (or the gateway's `502`/`504`), with exponential backoff and jitter (from `EventLifecycle:RetryDelay` up to 5 minutes) and
never before `Retry-After`; any other answer stops the consumer until the API restarts, while the API keeps serving.
Migrations contain no seed data: a new PostgreSQL database starts empty. Only the in-memory
fallback (no `ConnectionStrings__DefaultConnection`) preloads a dummy event with 50 seats. It has no
`IPurchaseSaleRepository`, so in Development (`ValidateOnBuild`) the Api needs PostgreSQL to start.

The Payment client is registered only when `Payment:BaseUrl` is set; payment is never faked in-process.
Development points it to the WireMock mock of `docker-compose.yml` (`http://localhost:3001/`), whose
`payment-api` stubs answer successfully, except that `/capture` answers 409 until the Frontend's `PATCH /authorize`
has approved the token (scenario `payment-authorize`, shared by both; its states are listed in the README).
To simulate a failure, set a scenario state with
`PUT /__admin/scenarios/payment-init/state` (`{"state":"Unavailable"}` or `"Timeout"`) or
`PUT /__admin/scenarios/payment-capture/state` (`"NotAuthorized"`, `"Unavailable"` or `"Timeout"`);
`POST /__admin/scenarios/reset` restores success. The success stubs are generated with
`scripts/openapitowiremock.exe -i wiremock/specs/booking-payment-expectations.yml -o wiremock -name payment-api`
from Booking's expectation of Payment, until Payment publishes its own spec. The scenario fields (states and priority) of
`capture-payment-success.json` and the `authorize-payment-*` stubs are added by hand: regenerating overwrites them, so
put them back afterwards. The Payment mock tests start
their own WireMock container with Testcontainers.

## Architecture

The dependency direction must remain:

```text
BookingService.Api
        |
        v
BookingService.Application
        |
        v
BookingService.Domain

BookingService.Api
        |
        v
BookingService.Infrastructure
        |
        v
BookingService.Domain
```

BookingService.Domain must not depend on any other project.

BookingService.Application may depend only on BookingService.Domain.

BookingService.Infrastructure may depend on BookingService.Application
and BookingService.Domain.

BookingService.Api may depend on BookingService.Application
and BookingService.Infrastructure.

Do not introduce dependencies that violate this direction.

### Domain Layer

The Domain project contains business concepts and rules.

It may contain:

Entities
Value Objects
Aggregates
Domain Events
Domain Exceptions
Domain Services
Repository abstractions when required by the domain

The Domain layer must not contain:

HTTP concerns
ASP.NET Core controllers/endpoints
Entity Framework implementations
Database-specific code
Configuration binding
Infrastructure implementations
External API clients

The Domain layer must remain independent of frameworks whenever practical.

### Application Layer

The Application project contains use cases and application orchestration.

It may contain:

Commands
Queries
Handlers
Application services
DTOs
Application interfaces
Validation
Behaviors

Application code must depend on abstractions rather than infrastructure
implementations.

Business rules that belong to the domain must not be duplicated in
Application.

### Infrastructure Layer

Infrastructure contains technical implementations.

It may contain:

Entity Framework Core
DbContext
Repository implementations
Database configurations
External service clients
Message bus implementations
Persistence
Infrastructure dependency injection

Infrastructure must implement abstractions defined by Domain or Application.

### API Layer

The API project is responsible for HTTP concerns.

It may contain:

Endpoints
HTTP request/response models when appropriate
Middleware
Authentication/authorization configuration
Dependency injection composition
API-specific configuration

The API must not contain business rules.

Standard endpoints include `GET /health` returning `{ "status": "ok" }` for the liveness probe, and `GET /health/ready`
for the readiness probe: 503 while a configured PostgreSQL or Redis is unreachable. Kafka is not checked: while
the broker is down, sales go on and their messages wait in the outbox.

### OpenAPI Contract Generation

The OpenAPI specification (`openapi.json`) must be generated directly from the compiled assembly without requiring a running web server or browser:

```bash
dotnet tool restore
dotnet swagger tofile --output openapi.json BookingService.Api/bin/Debug/net10.0/BookingService.Api.dll v1
```

*(Note: Prior compilation via `dotnet build` is required to produce `BookingService.Api/bin/Debug/net10.0/BookingService.Api.dll`).*

### General Rules

All code contributions must adhere to the rules defined in `.editorconfig` and pass `dotnet format --verify-no-changes`.

All commit messages must strictly follow the [Conventional Commits](https://www.conventionalcommits.org/) format (`feat:`, `fix:`, `chore:`, etc.), enforced locally via `.githooks/commit-msg`.

Do not create abstractions without a concrete architectural reason.

Do not move business logic into Infrastructure or API.

Do not introduce a pattern merely because it is commonly used.

Prefer the simplest implementation that preserves the architecture.

Do not perform unrelated refactoring.

Do not modify files outside the requested scope unless explicitly required.

Before changing architecture, inspect the existing solution and project
references.

### Design Decisions

Decisions the code alone does not explain. Record rules and their reasons here,
not descriptions of the current code (class lists, routes, migration progress):
`BookingService.Domain` and `BookingService.Application` are the source of truth
for the business model and use cases.

- **Scope:** an unauthenticated fan picks an available seat of an event, reserves it
  and purchases it. Out of scope: authentication, real payment gateway, sections
  and pricing calculations. Event search belongs to SearchService, not this service.
- **Seat choice:** the fan always chooses the seat; the backend never assigns one.
- **`InvalidOperationException` is a 500, not a 400:** it signals a server-side
  inconsistency, not a client error.
  not a client error. Only `ArgumentException` maps to 400.
- **The purchase is identified only by the `purchaseId` cookie:** `POST /purchase` issues
  it (HttpOnly, Secure, SameSite=Strict, Path = the request's `PathBase`: `/booking`
  through the gateway, whose `/` is reserved, and `/` on the internal domain and locally)
  and it expires with the session. No
  endpoint takes `purchaseId` in the route or body, so holding, releasing and paying
  always act on the caller's own purchase. A missing or malformed cookie is an expired
  session (401 `SESSION_EXPIRED`), never a new purchase. Cross-origin fronts need
  `Cors:AllowedOrigins` (credentialed CORS); without it the cookie only works same-origin.
- **Data ownership and venue inventory:** `Event` belongs to EventService and the
  venue map belongs to VenueService. Booking reads the immutable map version pinned
  by each event and snapshots the matching priced-zone seats on `EventSeat`,
  including the venue seat id, zone id and formatted seat label. There is no
  `VenueSeat` table and reserve, purchase and seat queries never look up VenueService.
  VenueService map versions are immutable, so the map is read when building inventory
  and snapshotted on arrival; a separate table would duplicate static map data without
  helping hot paths. VenueService outages can delay inventory creation or a safe
  pre-sales rebuild, but do not block event consumption or requests using existing
  local inventory. In-memory venue map data is only a local fallback/test fixture, not
  an integration.
- **Layer-by-layer refactor:** changes advance Domain → Application → Infrastructure
  → Api. The MVP-02 flow (buyer token, per-seat `X-Idempotency-Key`) is retired; only
  `tickets.IdempotencyKey` remains, kept for the tickets it sold. The seat routes keep the
  MVP-02 name `ticketId` for the event seat id; renaming it changes the contract.
- **Telemetry goes to Alloy over OTLP, and only the Api knows it:** the OpenTelemetry
  SDK packages live only in `BookingService.Api`, wired from `AddObservability()`;
  Application and Infrastructure may use `System.Diagnostics` `ActivitySource`/`Meter`
  (BCL, no package) but never the SDK. Everything is configured with the standard
  `OTEL_*` environment variables and nothing is exported unless
  `OTEL_EXPORTER_OTLP_ENDPOINT` is set, so `dotnet test` and `dotnet swagger tofile`
  need no collector. Spans carry no secrets or personal data: no headers, no cookies
  (`purchaseId`), no email, name or payment token, and no db statement
  parameters. `/health` and `/health/ready` are not recorded: probes would fill Tempo with
  nothing, though the metrics instrumentation has no filter and does measure them (route
  labels more, and no exemplar, because the probes' activity is not recorded).
  Metrics leave through that same exporter, so there is no `/metrics` endpoint and
  nothing for Alloy to scrape: default histogram buckets, exemplars `trace_based` so a
  bucket opens its trace, and no counter of our own for requests per second, which is
  `rate(http_server_request_duration_seconds_count[1m])`. Metric labels stay
  low-cardinality: route templates and status codes, never event, seat or session ids.
- **`Event` is a local replica fed by `events.lifecycle`:** reserve and purchase must not
  depend on EventService being up, and `event_seats` keeps its FK to `events`. The copy
  holds only what Booking uses (name, artist, venue and seat map version, dates, sales
  window, priced zones) and EventService's `version`, which decides whether a message is
  newer; it is never edited locally. The event is on sale while
  `sales_window.starts_at <= now < sales_window.ends_at`, by the clock, never by a message:
  outside it, starting a purchase and holding a seat answer `409 SALES_NOT_OPEN` or
  `SALES_CLOSED`. Listing stays readable, and a purchase started in time may still start the
  payment and pay after the window closes, so a buyer never loses seats already held.
- **Venue inventory snapshot:** each event's seats come from its pinned immutable map
  (`GET /venues/{venue_id}/map?version={venue_map_version}`), limited to zones priced by
  the event. The inventory stores VenueService's string ids, the seat `label`, and
  optional `row` separately on `EventSeat`; a separate `VenueSeat` table would duplicate
  static map data without helping the hot paths. The map is fetched
  asynchronously after event updates and by a periodic retrying worker, so VenueService
  outages delay only missing inventory. A changed venue or map version may replace the
  snapshot before sales start only while no seat has sold or ticketed. Reserve and
  purchase use only the local snapshot, so their availability is independent of
  VenueService. VenueService's `(row, label)` pair is unique only within a zone, so the
  stable string `VenueSeatId`, not the display label, is the inventory key. The WireMock
  success and failure stubs include hand-edited mappings; regenerating VenueService or
  Auth stubs overwrites those edits, so restore the scenarios and success-map response
  after generation.

### Workflow Protocol

When executing tasks or user requests, agents must follow the structured lifecycle tracked in `.agents/current/`:

1. **Analysis & Planning Phase**:
   - Save the incoming task description to `.agents/current/request.md`.
   - Inspect domain requirements, architecture, and the Design Decisions above.
   - Formulate the minimal implementation plan in `.agents/current/plan.md` and task instructions in `.agents/current/editor-task.md`.
   - Do not modify source code during this phase.

2. **Execution Phase**:
   - Implement strictly the approved scope defined in `.agents/current/editor-task.md`.
   - Touch only the files explicitly designated as writable targets.
   - Keep business logic in `BookingService.Domain` and application logic in `BookingService.Application`.
   - Document changes in `.agents/current/execution-report.md`.

3. **Audit & Verification Phase**:
   - Verify architectural boundaries and dependency directions.
   - Run verification commands (`dotnet build`, `dotnet test`, `dotnet format --verify-no-changes`, and OpenAPI generation) when applicable.
   - Document validation status and findings in `.agents/current/auditor-report.md`.

Detailed role guidelines are defined in `.agents/agents/analyst/agent.md`, `.agents/agents/editor/agent.md`, and `.agents/agents/auditor/agent.md`.