# BookingService (sap-atitos)
> **MVP-02: Event Search and Purchase (v1.0)**

Backend service responsible for ticket purchasing, idempotency handling, and unique ticket issuance for the event platform.

---

## Requirements
* [.NET 10 SDK](https://dotnet.microsoft.com/download)
* [Docker](https://docs.docker.com/get-docker/) with Docker Compose (PostgreSQL, Redis and Kafka for local development)

---

## Solution Structure (Clean Architecture & DDD)

The repository follows Domain-Driven Design and Clean Architecture principles:

```text
booking-service/
├── .github/workflows/             # CI/CD and release pipelines (validation.yml, release.yml)
├── .githooks/                     # Git hooks enforcing Conventional Commits (commit-msg)
├── BookingService.Api/            # Minimal APIs, endpoints, middleware, HTTP models
├── BookingService.Application/    # Use cases, application orchestration, DTOs, validations
├── BookingService.Domain/         # Core business entities (Ticket, Event), value objects, domain rules
├── BookingService.Infrastructure/ # EF Core + PostgreSQL persistence, migrations, Redis seat locks/cache, in-memory fallback
├── BookingService.Domain.Tests/   # xUnit unit tests for Domain
├── BookingService.Application.Tests/ # xUnit unit tests for Application use cases
├── BookingService.Infrastructure.Tests/ # xUnit tests for Infrastructure (PostgreSQL/Redis ones run when configured)
├── docker-compose.yml             # Local PostgreSQL, Redis and Kafka dependencies
├── scripts/                       # Lifecycle & release automation scripts (bump, changelog)
├── .agents/                       # Agent workflows
├── AGENTS.md                      # Global architecture rules & agent workflow protocol
└── BookingService.slnx            # Solution file
```

---

## How to Run Locally

1. **Configure Git hooks (Conventional Commits):**
   ```bash
   git config core.hooksPath .githooks
   ```

2. **Restore dependencies and build:**
   ```bash
   dotnet build
   ```

3. **Run the API:**
   ```bash
   docker compose up -d   # PostgreSQL on localhost:5433 and Redis on localhost:6381 (used by appsettings.Development.json), Kafka on localhost:9092
   dotnet run --project BookingService.Api
   ```
   In every environment but `Testing` the API applies pending EF Core migrations on startup. Migrations contain no seed data, so the
   database starts empty; only the in-memory fallback preloads a dummy event (`11111111-1111-1111-1111-111111111111`,
   "Rock Fest 2026") with 50 available seats (`A-1`..`A-50`), whose sales window stays open until 2099.
   To apply migrations manually instead: `dotnet tool restore && dotnet ef database update --project BookingService.Infrastructure --startup-project BookingService.Api`.
   Without `ConnectionStrings:DefaultConnection` it falls back to the in-memory store (data is lost on restart).
   Without `ConnectionStrings:Redis` seat reservations are kept in memory (not shared between instances) and nothing is cached.
   Without `ConnectionStrings:Kafka` (not set in Development; e.g. `localhost:9092`) the outbox relay does not run and
   `ticketSold` messages wait in the `outbox_messages` table; with it they are published to the topic `booking.ticketSold`.
   With it, the `events` table is also fed from EventService's topic `events.lifecycle`, which needs
   `EventService:BaseUrl` to load the published events on the first start (the API does not start without it).
   Optionally, set `VenueService:BaseUrl` with `Auth:BaseUrl`, `Auth:Username` and `Auth:Password` to build
   each event's inventory asynchronously from its pinned venue map. A worker retries missing maps after service
   outages; reserve and purchase continue to use local seat snapshots and never call VenueService.
   The map versions are immutable; the snapshot stores VenueService's string seat/zone IDs and the display label.
   No separate `VenueSeat` table or request-time lookup is used.

   **Purchase flow:** everything belongs to the purchase session identified by the `purchaseId` cookie.
   * `POST /purchase` starts the session (`Purchase:SessionDuration`, 10 minutes by default) and sets the cookie.
   * `POST /events/{eventId}/tickets/{ticketId}/reserve` holds a seat for the purchase (Redis key
     `booking:seat-lock:{ticketId}`, atomic Lua scripts) until the session expires; another purchase gets 409.
     `.../release` gives it back.
   * `POST /startpayment` gets the Payment token; `POST /purchase/pay` (with `Idempotency-Key`) sells every held seat
     and captures the payment. The same key returns the same tickets.
   * `GET /events/{eventId}/tickets` is cached in Redis for 30 s (invalidated on each sale) and hides reserved seats;
     each seat carries its `row`, `zoneId`, `zoneName` and `price` (EventService's unit: thousandths of a USD).
     `GET .../availability` reports `Reserved` for a locked seat and the same seat fields.

   **Payment mock:** Development points `Payment:BaseUrl` to the WireMock container of `docker-compose.yml`
   (`http://localhost:3001/`). It answers `POST /init` and `PATCH /capture`, which Booking calls, and `PATCH /authorize`
   (`{ cardDetails, token }` with an `Idempotency-Key` header), which the Frontend calls. `/capture` answers `409`
   until `/authorize` has approved the token, so a purchase through the mock needs that call first. A test chooses
   the results with `PUT http://localhost:3001/__admin/scenarios/{scenario}/state` and the body `{"state":"<state>"}`;
   `POST /__admin/scenarios/reset` puts every scenario back in `Started`.

   | Scenario | State | Effect |
   |---|---|---|
   | `payment-authorize` | `Started` (default) | Token pending: the next `/authorize` answers `200` `AUTHORIZED` and moves to `Authorized`. `/capture` answers `409`. |
   | | `Declining` | `/authorize` answers `400` `DECLINED` and the token is kept: set `Started` again to approve the next attempt. `/capture` answers `409`. |
   | | `LimitReached` | The next `/authorize` answers `429` `VOID` and moves to `Void`. |
   | | `Authorized` | `/authorize` answers `200` again and `/capture` answers `200`. |
   | | `Void` | `/authorize` answers `429` again and `/capture` answers `409`. |
   | `payment-init` | `Unavailable`, `Timeout` | `/init` answers `503`, or after 15 s. |
   | `payment-capture` | `NotAuthorized`, `Unavailable`, `Timeout` | `/capture` answers `409`, `503`, or after 15 s, whatever the token's state. |

   **VenueService/Auth mock:** the generated `venue-api` and `auth-api` stubs are checked in with the downloaded
   contracts. The pinned map success response includes multiple zones and seat labels; the `venue-map-failure`
   scenario can be set to `Unauthorized`, `Unavailable`, `Timeout`, or `NotFound`. Auth's `auth-login-failure`
   scenario supports `Unauthorized`, `Unavailable`, or `Timeout`. Set a state with
   `PUT http://localhost:3001/__admin/scenarios/{scenario}/state` and `{"state":"<state>"}`; each failure
   mapping resets its scenario to `Started` after one response. Reset all scenarios with
   `POST http://localhost:3001/__admin/scenarios/reset`. The success-map and failure scenarios are hand-edited;
   regenerating these stubs overwrites those edits, so reapply them after generation.

   For example, decline → approve → capture: set `Declining`, call `/authorize`, set `Started`, call `/authorize`
   again with a new key, then capture. N declines → `429` → capture `409`: set `Declining`, call `/authorize` N
   times, set `LimitReached`, call it once more, then capture. A network retry (same `Idempotency-Key`) gets the
   same answer and leaves the state where it was, because each state answers the same way again. WireMock does
   not store the keys, though: a retry sent after the test changed the state gets the new state's answer. The
   state is global, not per token, so the mock follows one purchase at a time.

4. **Explore the API:**
   * Swagger UI will be available at: `http://localhost:<port>/swagger` (in Development mode).
   * Health check endpoints: `GET /health` (liveness, returns `{ "status": "ok" }`) and `GET /health/ready`
     (readiness: 503 while a configured PostgreSQL or Redis is unreachable, with the status of each one).
   * Root status endpoint: `GET /`.

5. **Run the tests:**
   ```bash
   dotnet test
   ```
   PostgreSQL integration tests require Docker to be running: they start a disposable
   `postgres:17-alpine` container with [Testcontainers](https://dotnet.testcontainers.org/), apply the
   EF Core migrations to it and remove it afterwards. They never read `ConnectionStrings__DefaultConnection`
   or any other application setting, so `dotnet test` cannot touch your development database.
   Redis integration tests are skipped unless `ConnectionStrings__Redis` is set (e.g. `localhost:6381`).
   Kafka integration tests start their own broker with Testcontainers.

6. **Lint (code quality & formatting):**
   * Verify formatting (lint check):
     ```bash
     dotnet format --verify-no-changes
     ```
   * Automatically fix formatting:
     ```bash
     dotnet format
     ```

7. **Generate OpenAPI Specification (Contract):**
   * Restore local tools:
     ```bash
     dotnet tool restore
     ```
   * Generate `openapi.json` from the compiled assembly without requiring a running server or browser:
     ```bash
     dotnet swagger tofile --output openapi.json BookingService.Api/bin/Debug/net10.0/BookingService.Api.dll v1
     ```

---

## Environment Variables

Every setting can come from `appsettings*.json` or from an environment variable, where `__` replaces `:`
(`ConnectionStrings__Redis` sets `ConnectionStrings:Redis`). [`.env.example`](.env.example) lists them with the local
values; .NET does not load `.env` files, so pass it with `docker run --env-file .env` or copy the names into the
deployment manifest.

| Variable | Default | Purpose |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` enables Swagger UI; every environment but `Testing` applies EF Core migrations on startup. |
| `PathBase` | unset | Prefix the gateway keeps in front of every route (`/booking` in Shrine). Routes answer with or without it. |
| `ConnectionStrings__DefaultConnection` | unset | PostgreSQL (Npgsql format). Unset: in-memory store, data is lost on restart. |
| `ConnectionStrings__Redis` | unset | Redis (seat locks, purchase sessions, idempotency, cache). Unset: in memory, not shared between instances. |
| `Cors__AllowedOrigins__0`, `__1`, … | unset | Origins allowed to send the `purchaseId` cookie (credentialed CORS). Unset: any origin, but the cookie only works same-origin. |
| `ForwardedHeaders__KnownNetworks__0`, `__1`, … | unset | Networks (CIDR) whose `X-Forwarded-For` is trusted: the gateway's (Traefik). Loopback is always trusted; from any other sender the header is ignored. Unset behind the gateway: every client gets the gateway's IP and all share one purchase rate limit. |
| `RateLimit__Purchase__PermitLimit` | `10` | `POST /purchase` calls one client IP may make per window; over it, `429` `TOO_MANY_REQUESTS` with `Retry-After`. Counted per instance. Must be positive. |
| `RateLimit__Purchase__Window` | `00:01:00` | Length of that fixed window. Must be positive. |
| `Purchase__SessionDuration` | `00:10:00` | How long a purchase session holds its seats. Must be positive. |
| `Purchase__MaxSeats` | `3` | Seats one purchase session may hold. Must be positive. |
| `ConnectionStrings__Kafka` | unset | Kafka bootstrap servers (`host:port`; in Shrine, `resource.kafka.bootstrapServers`). With PostgreSQL, runs the relay that publishes the `ticketSold` outbox and the consumer that copies EventService's `events.lifecycle` into the `events` table. Unset: messages wait in `outbox_messages` and no event is received. |
| `Kafka__TopicPrefix` | `booking.` | Each message goes to the topic `{TopicPrefix}{type}` (`booking.ticketSold`). ASCII letters, digits, `.`, `_` and `-` only. |
| `EventService__BaseUrl` | unset | EventService's public endpoints, from which the consumer loads the published events on the group's first start or after a stop longer than the topic's 7-day retention. Required when `ConnectionStrings__Kafka` and PostgreSQL are set: the API does not start without it. The load is retried only on a timeout, `429` or `503` (EventService's contract), or the gateway's `502` or `504`; any other answer, such as the `404` of a wrong URL, stops the consumer until the API restarts. |
| `EventLifecycle__Topic` | `events.lifecycle` | EventService's topic. ASCII letters, digits, `.`, `_` and `-` only. |
| `EventLifecycle__GroupId` | `booking-service` | Consumer group of the topic, as EventService's contract gives it. |
| `EventLifecycle__RetryDelay` | `00:00:05` | How long the consumer waits before reading again a message the database failed to store, and the first backoff after a broker or EventService failure: it doubles, with jitter, up to 5 minutes, and never ends before EventService's `Retry-After`. Must be positive. |
| `VenueService__BaseUrl` | unset | Optional VenueService base URL. When set, asynchronously builds each event's local seat inventory from its pinned map after event updates and during periodic scans. Unset: no VenueService client or worker is registered. |
| `Auth__BaseUrl` | unset | Auth login base URL; required with `VenueService__BaseUrl`. |
| `Auth__Username` | unset | Partner username for Auth; required with `VenueService__BaseUrl`. |
| `Auth__Password` | unset | Partner password for Auth; required with `VenueService__BaseUrl`. Supply through an environment/deployment secret, never a committed file. |
| `Outbox__PollInterval` | `00:00:01` | How often the relay looks for pending messages. Must be positive. |
| `Outbox__BatchSize` | `100` | Most messages published in one cycle. Must be positive. |
| `Outbox__PublishTimeout` | `00:00:05` | How long one publication may take before it is retried in the next cycle. Must be positive. |
| `Payment__BaseUrl` | unset | Payment through the gateway on the platform network (`http://platform.traefik/ninjava-payments/`). Development points it to the WireMock mock (`http://localhost:3001/`). Unset: the Payment client is not registered. |
| `Payment__InitTimeout` | `00:00:05` | How long Booking waits for Payment's `/init`. |
| `Payment__CaptureTimeout` | `00:00:10` | How long Booking waits for each `/capture`. Must be positive. |
| `Payment__CaptureAttempts` | `1` | Capture timeouts the payment margin covers: below `CaptureTimeout × CaptureAttempts` of session time left, `/startpayment` and "Pagar" answer `401`. Must be positive. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset | OTLP collector for traces and metrics (Alloy in Shrine). Unset: nothing is exported. The other standard `OTEL_*` variables (`OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES`) apply as usual. |

The container listens on port `8080` (`EXPOSE 8080`, the .NET image default). Secrets (database password) go
through the deployment's secret store, never in a committed file.

## Business Metrics

The booking flow's counters (meter `BookingService`, exported over OTLP with the HTTP and runtime metrics). Each counts
one use-case call and is labelled only by `status`, the use case's result enum; Prometheus adds `_total`.

| Metric | Use case | `status` values |
|---|---|---|
| `booking.purchase.sessions` | `POST /purchase` | `StartPurchaseStatus` (`Started`, `Invalid`) |
| `booking.seat.reservations` | hold a seat | `HoldSeatStatus` (`Held`, `AlreadySold`, `HeldByAnotherPurchase`, `SeatLimitReached`, …) |
| `booking.seat.releases` | release a held seat | `ReleaseHeldSeatStatus` |
| `booking.payments` | `/startpayment` | `StartPaymentStatus` (`Started`, `PaymentUnavailable`, `PaymentTimeout`, …) |
| `booking.purchases` | `/purchase/pay` | `ConfirmPurchaseStatus` (`Purchased`, `Replayed`, `AlreadySold`, `IdempotencyKeyConflict`, …) |
| `booking.purchase.store_failures` | after a paid sale | label `store`: `purchase_session`, `seat_lock`, `event_seats_cache` |

Expired sessions show up as `status="SessionExpired"` on the use case that found them. Each use case also opens a span
(`StartPurchase`, `HoldSeat`, `ReleaseHeldSeat`, `StartPayment`, `ConfirmPurchase`) under the HTTP span, tagged with
`status` and, where the request has them, `booking.event.id` and `booking.event_seat.id`.

---

## Branch Strategy

We follow a structured branching model based on `main` and `dev` branches:

```
[main]  <── (PR de release / validado 100%) ── [dev]
                                                 │
                                                 ├──> [feature/TASK-ID] ──> (PR a dev)
```

### Branches

* **`main`**:
  * Represents production-ready, stable code.
  * Only contains code that has been 100% verified, tested, and approved in `dev`.
  * Direct commits to `main` are restricted.

* **`dev`**:
  * Integration branch where all completed features arrive and are tested before reaching `main`.
  * All work passes through `dev`.

* **`feature/<nombre-o-id-tarea>`**:
  * Working branches for individual features or pair programming tasks (e.g., `feature/VAL-02-validations`, `feature/MOCK-01-entities`).
  * Always branched off **`dev`**.

### Development Workflow

1. **Update and branch off `dev`:**
   ```bash
   git checkout dev
   git pull origin dev
   git checkout -b feature/<TASK-ID>-<descripcion-corta>
   ```

2. **Implement and verify locally:**
   ```bash
   dotnet build
   dotnet test
   dotnet format --verify-no-changes
   ```

3. **Open a Pull Request:**
   * Target branch: **`dev`** (never directly to `main`).
   * Include a description of changes and requirements satisfied.

4. **Merge to `main`:**
   * Once all features of the sprint/MVP are verified in `dev`, a Pull Request from `dev` to `main` is created for final release.

---

## Release & Versioning Scripts

The repository includes automation scripts in `scripts/` to manage Conventional Commit changelogs and automated semantic version releases:

### Prerequisites
* Bash environment (Git Bash, WSL, Linux, or macOS). Both scripts require LF line endings.
* [GitHub CLI (`gh`)](https://cli.github.com) authenticated (`gh auth login`).
* .NET SDK installed (for automated preflight verification with `dotnet test`).

### 1. Changelog Generation (`scripts/changelog.sh`)
Generates Markdown release notes from Conventional Commits since the previous stable release tag:

```bash
# Preview release notes for upcoming release against HEAD
bash scripts/changelog.sh HEAD

# Generate release notes for an existing tag
bash scripts/changelog.sh v1.0.0
```

### 2. Version Bump & Release Tagging (`scripts/bump.sh`)
Calculates the next semantic version, runs preflight validations, creates an annotated git tag, and pushes it to `origin` (triggering the release workflow):

```bash
# Interactive mode (checks status, displays version choices, prompts confirmation)
bash scripts/bump.sh

# Direct bump with auto-confirmation
bash scripts/bump.sh --patch -y
bash scripts/bump.sh --minor -y
bash scripts/bump.sh --major -y

# Pre-release tag
bash scripts/bump.sh --alpha
bash scripts/bump.sh --beta

# Dry run (inspect next version calculation without modifying or pushing tags)
bash scripts/bump.sh --dry-run
```

#### Preflight Checks Performed by `bump.sh`:
1. Current branch is `main`.
2. Working tree is clean (no modified, staged, or untracked files).
3. Local `main` branch is up to date with `origin/main`.
4. CI workflow (`validation.yml`) passed on GitHub for current commit (`HEAD`).
5. Unit test suite passes locally (`dotnet test`).

---

## CI/CD & Automated Pipelines

The repository features automated GitHub Actions workflows to guarantee code quality and automate releases:

### 1. PR & Validation Pipeline (`.github/workflows/validation.yml`)
* **Trigger:** Pull Requests and pushes to `main` and `dev`.
* **Jobs:**
  * **Code Quality & Linting:** Enforces C# styling via `dotnet format --verify-no-changes`.
  * **Tests:** Restores dependencies and runs unit tests via `dotnet test`.

### 2. Release Pipeline (`.github/workflows/release.yml`)
* **Trigger:** Pushing a version tag matching `v*` (e.g., `v1.0.0`, `v1.1.0`, `v0.1.0-alpha`), typically initiated via `scripts/bump.sh`.
* **Permissions:** `contents: write` (grants permission to publish releases and upload asset files).
* **Pipeline Steps:**
  1. **Full History Checkout:** Clones the repository with `fetch-depth: 0` so `git describe` and `scripts/changelog.sh` have access to the complete history of tags and commits.
  2. **SDK Setup & Tooling Restore:** Configures .NET 10.0.x SDK and runs `dotnet restore` and `dotnet tool restore` (installing local CLI tools such as Swashbuckle CLI).
  3. **Build:** Compiles the solution with `dotnet build`.
  4. **OpenAPI Contract Generation:** Extracts the versioned API specification directly from the compiled assembly without needing a running server:
     ```bash
     dotnet swagger tofile --output openapi.json BookingService.Api/bin/Debug/net10.0/BookingService.Api.dll v1
     ```
  5. **Changelog Generation:** Runs `bash scripts/changelog.sh "${{ github.ref_name }}" > release-notes.md` to parse Conventional Commits since the previous release.
  6. **GitHub Release Publication:** Uses the GitHub CLI (`gh release create`) authenticated with `GH_TOKEN: ${{ github.token }}` to publish the release titled with the tag name, embedding the release notes in the body, and attaching `openapi.json` as an asset.
