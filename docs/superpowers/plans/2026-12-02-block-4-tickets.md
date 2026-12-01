# Block 4 — Tickets Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every paid seat becomes a ticket with an HMAC-signed QR, shown in "My tickets", emailed (with the PDF) through a transactional outbox, viewable in the app, and refunded automatically if the email can't be delivered.

**Architecture:** `Tickets` and `OutgoingEmails` rows are written in the same transaction that marks an order Paid. A background `EmailOutboxSender` claims due rows with a lease (`FOR UPDATE SKIP LOCKED`), renders/sends them over SMTP (MailKit) and retries 5 times over ~30 min; the final failure calls `PaymentEventHandler.HandleEmailUndeliverableAsync`, which cancels the tickets, frees the seats and runs the existing two-phase refund. QR (QRCoder) and PDF (QuestPDF) are generated on the server from one document model.

**Tech Stack:** .NET 10, EF Core 10 + Npgsql, QRCoder, QuestPDF (Community), MailKit/MimeKit, xUnit v3 + Testcontainers (PostgreSQL, Mailpit); React 19 + TS + TanStack Query, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-01-block-4-tickets-design.md`

**How to run commands:** repo in WSL `~/proyectos/seatline`. API: `cd api && dotnet test` (Docker running). EF: `cd api && dotnet tool restore && dotnet ef migrations add <Name> --project src/Seatline.Api --output-dir Data/Migrations`. Web: `export NVM_DIR="$HOME/.nvm"; . "$NVM_DIR/nvm.sh"; cd web && npm run lint && npm run format:check && npm test && npm run build` (nvm npm first on PATH). If `docker compose up --build` can't restore NuGet: `docker build --network host -t seatline-api ./api` and `docker build --network host -t seatline-web --build-arg VITE_API_URL=http://localhost:8080 ./web`, then `docker compose up -d --no-build`.

## Global Constraints

- Code, identifiers, commits, docs in English; Conventional Commits, no attribution trailers. UI copy, email and PDF text in English **and** Spanish (`web/src/i18n/en.ts` + `es.ts` for the web; API templates keyed by `en` | `es`).
- Branch `feat/block-4-tickets`. Never push; merge to `main` only when Portu asks.
- `TreatWarningsAsErrors` on; Microsoft packages on the 10.x line; `dotnet format --verify-no-changes` clean.
- Ticket code: `SL1.{ticketId:N}.{signature}`, signature = base64url (no padding) HMAC-SHA256 over UTF-8 `SL1.{ticketId:N}` with `Tickets:SigningKey` (required, ≥ 32 chars). Verify with `CryptographicOperations.FixedTimeEquals`.
- Ticket status strings: `Valid`, `Used`, `Cancelled`. Unique (`ScreeningId`, `SeatId`) on `Tickets`.
- Order language: `en` | `es`, anything else → `en`; updated while Pending, final once Paid.
- Outbox status strings: `Pending`, `Sent`, `Failed`, `NotSent`. One row per order (unique `OrderId`).
- Retry delays after failures 1–5: 30 s, 2 min, 5 min, 10 min, 15 min; the 6th failure → `Failed` → `HandleEmailUndeliverableAsync`. Lease 2 min. Claim batch 10. Poll `Email:PollSeconds` = 5.
- `Email:Enabled` default `false` → rows `NotSent`, no worker, never refunded. docker-compose: enabled, `Smtp:Host` = `mailpit`, `Smtp:Port` = 1025, no auth, `Email:From` = `tickets@seatline.dev`, `Email:FromName` = `Seatline`.
- New refund reason code `email_undeliverable` (alongside `seats_taken`, `screening_cancelled`, `screening_started`, `duplicate_payment`).
- PDF attachment name `seatline-tickets-{first 8 hex chars of orderId}.pdf`.
- Never lock an order row while holding a reservation lock; no network/SMTP call while an order lock or a claimed-row transaction is open. Seat broadcasts only after commit.
- Owner-only endpoints answer 404 to anyone else. Errors are RFC 7807 problem details.

## Review Focus

1. A code that pairs one ticket's id with another ticket's valid signature must not verify. → test in Task 1.
2. A movie title containing HTML (`<script>`) must be encoded in the email and the viewer. → test in Task 2.
3. A sender that crashes after SMTP accepted the message but before marking it Sent: the lease expires and the row is retried (a duplicate email is acceptable, a lost one is not). → test in Task 4.
4. Undeliverable email for a screening that already started: money refunded, tickets cancelled, seats stay sold. → test in Task 5.
5. Downloading the PDF of a refunded (email-undeliverable) order answers 404, and My tickets shows those tickets as Cancelled. → tests in Task 6.

---

### Task 1: Tickets, signed codes and backfill

**Files:**
- Create: `api/src/Seatline.Api/Tickets/Ticket.cs`, `TicketOptions.cs`, `TicketCodes.cs`, `TicketBackfill.cs`
- Create: migration `Data/Migrations/*_Tickets.cs`
- Modify: `Data/AppDbContext.cs`, `Payments/PaymentEventHandler.cs` (create tickets when setting Paid), `Data/DatabaseInitializer.cs` (backfill after migrations), `Program.cs`, `appsettings.json`, `docker-compose.yml` (`Tickets__SigningKey` dev default), `render.yaml` (`Tickets__SigningKey: generateValue: true`), test factory (`Tickets:SigningKey`)
- Test: `api/tests/Seatline.Api.Tests/TicketTests.cs`, `TicketCodesTests.cs`

**Interfaces:**
- Produces:
  - `enum TicketStatus { Valid, Used, Cancelled }`; `Ticket { Guid Id; Guid OrderId; Guid ScreeningId; Guid SeatId; string Row; int Number; TicketStatus Status; DateTimeOffset CreatedAt; DateTimeOffset? UsedAt; Guid? UsedByUserId }` — table `Tickets`, status as string, unique (`ScreeningId`, `SeatId`), index `OrderId`, FK order (cascade).
  - `TicketOptions { string SigningKey }` section `Tickets`, validated ≥ 32 chars on start.
  - `TicketCodes` (singleton): `string Create(Guid ticketId)`, `bool TryVerify(string? code, out Guid ticketId)`.
  - `static IReadOnlyList<Ticket> Ticket.IssueFor(Order order, DateTimeOffset now)` — one `Valid` ticket per `OrderSeat`, Guid v7 ids.
  - `TicketBackfill.RunAsync(AppDbContext db, TimeProvider clock, CancellationToken ct): Task<int>` — tickets for Paid orders that have none (Task 2 extends it with the `NotSent` outbox row).

- [ ] **Step 1: Write the failing tests**

```csharp
// TicketCodesTests (pure, no DB)
[Fact] Created_code_verifies_to_its_ticket()                 // "SL1." prefix, TryVerify → true, same id
[Theory] Tampered_codes_do_not_verify(...)                   // one changed char in id / signature, "SL2." version,
                                                             // missing parts, "", null, garbage → false
[Fact] Id_of_one_ticket_with_the_signature_of_another_does_not_verify()   // Review Focus 1
[Fact] A_code_signed_with_another_key_does_not_verify()
// TicketTests (DB)
[Fact] Paying_creates_one_ticket_per_seat()                  // 3 seats → 3 Valid tickets with the order's rows/numbers
[Fact] Redelivered_paid_event_creates_no_more_tickets()
[Fact] Refunded_order_has_no_tickets()                       // late payment with seats taken
[Fact] Database_refuses_two_tickets_for_the_same_screening_seat()
[Fact] Backfill_gives_old_paid_orders_their_tickets_once()   // Paid order inserted without tickets → RunAsync → tickets; again → 0
[Fact] Missing_signing_key_stops_the_api()
```

- [ ] **Step 2: Run** `dotnet test --filter "TicketTests|TicketCodesTests"` — Expected: FAIL (types missing).
- [ ] **Step 3: Implement.** Tickets are added in `DecidePaidAsync` in the same `SaveChangesAsync` that sets `Paid`.
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS (175 existing + new).
- [ ] **Step 5: Commit** `feat(api): tickets with signed codes, issued when an order is paid`

### Task 2: Purchase language, QR images and the email outbox row

**Files:**
- Create: `api/src/Seatline.Api/Tickets/QrImages.cs`, `TicketDocuments.cs`
- Create: `api/src/Seatline.Api/Emails/OutgoingEmail.cs`, `TicketEmailRenderer.cs`, `TicketEmailComposer.cs`, `EmailOptions.cs`
- Create: migration `*_OrderLanguageAndOutbox.cs`
- Modify: `Payments/Order.cs` (`Language`), `Payments/CheckoutService.cs` + `Controllers/OrdersController.cs` (checkout body), `Payments/PaymentEventHandler.cs` (insert outbox row with the tickets), `Tickets/TicketBackfill.cs` (`NotSent` row), `AppDbContext.cs`, `Program.cs`, `appsettings.json`
- Test: `api/tests/Seatline.Api.Tests/TicketEmailTests.cs`, extend `CheckoutTests.cs`

**Interfaces:**
- Consumes: `Ticket`, `TicketCodes` (Task 1).
- Produces:
  - `Order.Language` (`varchar(2)`, default `en`); `sealed record CheckoutRequest(string? Language)` (optional body).
  - `QrImages` (singleton): `byte[] Png(string payload)`, `string Svg(string payload)` (QRCoder, ECC level M).
  - `TicketDocuments.LoadAsync(Guid orderId, CancellationToken ct): Task<TicketDocument?>` → `TicketDocument(Guid OrderId, string Language, string CustomerEmail, string MovieTitle, string HallName, DateTimeOffset StartsAtLocal, IReadOnlyList<TicketLine> Tickets)`, `TicketLine(Guid Id, string Row, int Number, string Code, TicketStatus Status)`; local time in `Screenings:TimeZone`. Shared by email, PDF and viewer.
  - `enum OutgoingEmailStatus { Pending, Sent, Failed, NotSent }`; `OutgoingEmail { Guid Id; Guid OrderId; string To; string? Subject; string? HtmlBody; string? TextBody; string Language; OutgoingEmailStatus Status; int Attempts; DateTimeOffset NextAttemptAt; DateTimeOffset? LeaseUntil; string? LastError; DateTimeOffset CreatedAt; DateTimeOffset? SentAt }` — unique `OrderId`.
  - `TicketEmailRenderer.Render(TicketDocument doc): RenderedEmail(string Subject, string HtmlBody, string TextBody)` — HTML-encoded values; one placeholder `{{qr:<ticketId:N>}}` per ticket where its QR image goes; subject en "Your tickets for {title}", es "Tus entradas para {title}".
  - `static string TicketEmailRenderer.QrPlaceholder(Guid ticketId)`.
  - `TicketEmailComposer.Compose(TicketDocument doc, bool sendingEnabled, DateTimeOffset now): OutgoingEmail` — `NotSent` when disabled; on a render exception returns a `Pending` row with null body and `LastError` (never throws).
  - `EmailOptions { bool Enabled = false; string From = "tickets@seatline.dev"; string FromName = "Seatline"; int PollSeconds = 5 }` section `Email`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Checkout_stores_the_purchase_language()                // body { language: "es" } → Order.Language "es"; "fr"/none → "en"
[Fact] Checkout_reusing_a_pending_order_updates_its_language()
[Fact] Paying_writes_one_outbox_row_with_the_tickets()       // same transaction: row exists iff order Paid; To = account email
[Fact] Spanish_order_gets_a_spanish_email()                  // Subject starts "Tus entradas para"
[Fact] Email_has_one_qr_placeholder_per_ticket()
[Fact] Html_in_the_movie_title_is_encoded()                  // Review Focus 2: title "<script>x</script>" → no raw "<script>"
[Fact] Render_failure_still_pays_and_leaves_a_pending_row()  // renderer stub throws → order Paid, tickets, row Pending, HtmlBody null, LastError set
[Fact] Sending_disabled_writes_NotSent()
[Fact] Backfill_adds_a_NotSent_row()
```

- [ ] **Step 2: Run** `dotnet test --filter "TicketEmailTests|CheckoutTests"` — Expected: FAIL.
- [ ] **Step 3: Implement.** Composition happens inside the Paid transaction from data already loaded there (no network call); make the renderer swappable for the failure test (interface or factory — builder's choice).
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): purchase language and ticket email outbox`

### Task 3: Ticket PDF

**Files:**
- Create: `api/src/Seatline.Api/Tickets/TicketPdf.cs` (+ font asset if used)
- Modify: `Controllers/OrdersController.cs` (`GET /api/orders/{id}/tickets.pdf`), `Program.cs` (QuestPDF licence), `Seatline.Api.csproj`
- Test: `api/tests/Seatline.Api.Tests/TicketPdfTests.cs`

**Interfaces:**
- Consumes: `TicketDocuments`, `QrImages` (Task 2).
- Produces: `TicketPdf.Render(TicketDocument doc): byte[]` (one page per ticket, language from `doc.Language`); `static string TicketPdf.FileName(Guid orderId)` → `seatline-tickets-{orderId:N}[..8].pdf`. Endpoint: owner + `Paid` only, else 404; `application/pdf`, `Content-Disposition` attachment with that name.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Pdf_of_a_paid_order_is_a_pdf_with_one_page_per_ticket()   // bytes start "%PDF"; page count == ticket count (QuestPDF/PdfPig or count "/Type /Page")
[Fact] Pdf_is_owner_only()                                        // other user → 404
[Fact] Pdf_of_a_pending_order_is_404()
[Fact] Pdf_file_name_uses_the_order_prefix()
```

- [ ] **Step 2: Run** `dotnet test --filter TicketPdfTests` — Expected: FAIL.
- [ ] **Step 3: Implement** in the visual identity (paper #EDF1EC, ink #1C2754, ticket yellow #F3C53A accent).
- [ ] **Step 4: Run** `cd api && dotnet test`; build the API image and download one PDF from the running container (`curl` with a customer token) — Expected: PASS and a readable PDF from the chiseled image (if it can't render, switch to the non-chiseled `aspnet:10.0-noble` and say why in the commit).
- [ ] **Step 5: Commit** `feat(api): printable ticket PDF`

### Task 4: Email sender

**Files:**
- Create: `api/src/Seatline.Api/Emails/SmtpOptions.cs`, `ISmtpSender.cs`, `MailKitSmtpSender.cs`, `TicketEmailMessageBuilder.cs`, `EmailOutboxSender.cs`, `EmailRetry.cs`
- Modify: `Program.cs` (register sender only when `Email:Enabled`), `appsettings.json`, `docker-compose.yml` (Email/Smtp for Mailpit), test csproj (Testcontainers module or generic container for `axllent/mailpit`)
- Test: `api/tests/Seatline.Api.Tests/EmailSenderTests.cs`, `MailpitEndToEndTests.cs`

**Interfaces:**
- Consumes: `OutgoingEmail`, `TicketEmailRenderer`, `TicketDocuments`, `QrImages` (Task 2), `TicketPdf` (Task 3).
- Produces:
  - `SmtpOptions { string Host; int Port = 25; string? Username; string? Password; bool UseSsl }` section `Smtp`.
  - `ISmtpSender { Task SendAsync(MimeMessage message, CancellationToken ct); }`, `MailKitSmtpSender`.
  - `TicketEmailMessageBuilder.Build(OutgoingEmail email, TicketDocument doc, byte[] pdf): MimeMessage` — placeholders → `cid:` inline PNGs, PDF attached with `TicketPdf.FileName`.
  - `static class EmailRetry { IReadOnlyList<TimeSpan> Delays = [30s, 2m, 5m, 10m, 15m]; int MaxAttempts = 6; TimeSpan Lease = 2 min }`.
  - `EmailOutboxSender : BackgroundService` with `Task<int> SendDueAsync(CancellationToken ct)` (claims, renders if body null, sends, records outcome; returns rows sent). After the 6th failure: `Failed` then `PaymentEventHandler.HandleEmailUndeliverableAsync(orderId)` — until Task 5 exists, call it through an `IEmailUndeliverableHandler` interface with a no-op registration that Task 5 replaces.

- [ ] **Step 1: Write the failing tests** (fake `ISmtpSender` recording messages, failing on demand; `FakeTimeProvider`)

```csharp
[Fact] Due_row_is_sent_with_qr_images_and_the_pdf()          // 1 message, To/Subject from the row, one inline image per ticket, PDF attachment name
[Fact] Failure_schedules_the_backoff()                       // attempts 1..5 → NextAttemptAt = now + 30s, 2m, 5m, 10m, 15m
[Fact] Sixth_failure_marks_failed_and_reports_undeliverable() // IEmailUndeliverableHandler called once with the order id
[Fact] Pending_row_without_body_is_rendered_then_sent()
[Fact] Two_senders_at_once_send_a_row_once()
[Fact] Expired_lease_is_claimed_again()                      // Review Focus 3: row with LeaseUntil in the past and Status Pending → sent
[Fact] NotSent_rows_are_never_sent()
// MailpitEndToEndTests
[Fact] Paid_order_email_reaches_a_real_smtp_server()         // Mailpit container; its HTTP API shows 1 message with the PDF attachment
```

- [ ] **Step 2: Run** `dotnet test --filter "EmailSenderTests|MailpitEndToEndTests"` — Expected: FAIL.
- [ ] **Step 3: Implement.** Claim with `UPDATE … SET LeaseUntil = now + lease WHERE Id IN (SELECT … FOR UPDATE SKIP LOCKED LIMIT 10) RETURNING *`; send outside any transaction.
- [ ] **Step 4: Run** `cd api && dotnet test` and `docker compose config` — Expected: PASS / valid.
- [ ] **Step 5: Commit** `feat(api): outbox email sender with retries`

### Task 5: No email, no charge

**Files:**
- Modify: `Payments/PaymentEventHandler.cs` (`HandleEmailUndeliverableAsync`, implements `IEmailUndeliverableHandler`), `Payments/Order.cs` (`RefundReasons.EmailUndeliverable`), `Reservations/SeatReservationService.cs` (`ReleaseSoldSeatsAsync`), `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/EmailUndeliverableTests.cs`

**Interfaces:**
- Consumes: `IEmailUndeliverableHandler` (Task 4), the existing two-phase refund (`CompleteRefundAsync`), `ISeatChangeNotifier`.
- Produces:
  - `Task PaymentEventHandler.HandleEmailUndeliverableAsync(Guid orderId, CancellationToken ct)` — spec "No email, no charge" steps 1–3; `Paid` only, else no-op.
  - `Task<bool> SeatReservationService.ReleaseSoldSeatsAsync(Guid screeningId, Guid holdId, CancellationToken ct)` — deletes the `Sold` rows of that hold under the block-2 lock order, only if the screening hasn't started; notifies `available` after commit.
  - `RefundReasons.EmailUndeliverable = "email_undeliverable"`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Undeliverable_email_cancels_tickets_frees_seats_and_refunds_once()   // tickets Cancelled, seats available, order Refunded,
                                                                             // reason "email_undeliverable", refund key "refund-{id}" once
[Fact] Repeating_undeliverable_changes_nothing()
[Fact] Undeliverable_after_the_screening_started_keeps_seats_sold()         // Review Focus 4
[Fact] Undeliverable_for_a_non_paid_order_is_a_no_op()
[Fact] Failed_refund_resumes_through_the_sweeper()                          // FailNextRefund → Refunding → sweep → Refunded
[Fact] Freed_seats_are_broadcast_available()
```

- [ ] **Step 2: Run** `dotnet test --filter EmailUndeliverableTests` — Expected: FAIL.
- [ ] **Step 3: Implement**, keeping "order lock first, reservation locks inside the reservation service".
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): refund and cancel tickets when they cannot be emailed`

### Task 6: Ticket and email endpoints

**Files:**
- Create: `api/src/Seatline.Api/Controllers/TicketsController.cs`, `api/src/Seatline.Api/Tickets/TicketContracts.cs`
- Modify: `Controllers/OrdersController.cs` (`GET /api/orders/{id}/email`)
- Test: `api/tests/Seatline.Api.Tests/TicketEndpointTests.cs`

**Interfaces:**
- Consumes: `TicketDocuments`, `QrImages`, `OutgoingEmail` (Task 2), `TicketPdf` (Task 3).
- Produces:
  - `GET /api/tickets` → `TicketDto(Guid Id, Guid OrderId, string Status, string Row, int Number, TicketScreeningDto Screening)[]`, `TicketScreeningDto(Guid Id, string MovieTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string HallName)`; caller's tickets, upcoming first then past (most recent first).
  - `GET /api/tickets/{id}/qr.svg` → `image/svg+xml` (owner).
  - `GET /api/orders/{id}/email` → `OrderEmailDto(string To, string Subject, string Html, string Status, DateTimeOffset? SentAt, string AttachmentName)`; `Html` with `data:image/png;base64,…` per placeholder; 404 until the order has an outbox row with a body (owner).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] My_tickets_lists_only_mine_upcoming_first()
[Fact] Qr_svg_is_owner_only_and_encodes_the_ticket_code()     // other user → 404; SVG non-empty
[Fact] Email_viewer_returns_the_stored_email_with_inline_images()   // one "data:image/png" per ticket, status "NotSent" when disabled
[Fact] Email_viewer_is_owner_only()
[Fact] Refunded_order_pdf_is_404_and_its_tickets_show_cancelled()   // Review Focus 5
```

- [ ] **Step 2: Run** `dotnet test --filter TicketEndpointTests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): my tickets, QR and email viewer endpoints`

### Task 7: Web — My tickets

**Files:**
- Create: `web/src/lib/tickets.ts`, `web/src/lib/tickets.test.ts`, `web/src/pages/TicketsPage.tsx`, `web/src/components/QrDialog.tsx`
- Modify: `web/src/lib/api.ts` (authenticated text/blob fetch), `web/src/App.tsx` (`/tickets`, RequireAuth, lazy), `web/src/components/Layout.tsx` (header link "My tickets"), `web/src/pages/AccountPage.tsx` (link instead of placeholder), `web/src/i18n/en.ts`, `es.ts`

**Interfaces:**
- Consumes: Task 6 endpoints.
- Produces:
  - `tickets.ts`: types `Ticket`, `TicketStatus = 'Valid' | 'Used' | 'Cancelled'`; `ticketsApi = { list(), qrSvg(id): Promise<string>, orderPdf(orderId): Promise<Blob>, orderEmail(orderId) }`; `groupByScreening(tickets: Ticket[], now: number): { upcoming: TicketGroup[]; past: TicketGroup[] }` (`TicketGroup = { screening, tickets }`, groups ordered upcoming ascending, past descending, seats by row then number); `downloadBlob(blob, fileName)`.
  - `apiFetchText(path)`, `apiFetchBlob(path)` in `api.ts` with the same token refresh as `apiFetch`.
  - `QrDialog({ ticket, onClose })`: large QR on white, row/seat, movie; uses existing `Dialog`.

- [ ] **Step 1: Write the failing tests**

```ts
test('groupByScreening splits upcoming and past and orders them')
test('groupByScreening sorts seats by row then number')
```

- [ ] **Step 2: Run** `npm test` — Expected: FAIL.
- [ ] **Step 3: Implement** the page per spec "What the customer sees" item 2 (past dimmed; Cancelled tickets shown as such with no QR button).
- [ ] **Step 4: Run** the web checks — Expected: PASS.
- [ ] **Step 5: Commit** `feat(web): my tickets page with full-screen QR`

### Task 8: Web — order page tickets, PDF, email viewer and language

**Files:**
- Create: `web/src/components/EmailViewerDialog.tsx`
- Modify: `web/src/pages/OrderPage.tsx`, `web/src/lib/purchase.ts` (checkout sends `{ language }`, `RefundReason` + `email_undeliverable`), `web/src/pages/ScreeningPage.tsx` (pass language), `web/src/i18n/en.ts`, `es.ts`

**Interfaces:**
- Consumes: `ticketsApi`, `groupByScreening`, `QrDialog`, `downloadBlob` (Task 7); `language` from `web/src/i18n`.
- Produces: Paid order page shows its tickets (QR buttons), "Download PDF", "See the email we sent you" (dialog: subject, to, sandboxed `<iframe srcdoc sandbox="">`, attachment link downloading the PDF, `NotSent` note "The demo doesn't send emails; this is the email you would receive"); Refunded with `email_undeliverable` shows the cancelled-purchase message.

- [ ] **Step 1:** Implement; run the web checks — Expected: PASS.
- [ ] **Step 2:** Rebuild the stack and check in a browser (customer@seatline.dev): buy with the simulated gateway → order page shows tickets and QR; PDF downloads and opens; the email appears in Mailpit (http://localhost:8025) with QR images and the PDF; the in-app viewer shows the same email; My tickets lists the purchase; Spanish and English copy present.
- [ ] **Step 3: Commit** `feat(web): tickets, PDF and email viewer on the order page`

### Task 9: Docs and full verification

**Files:**
- Modify: `README.md` (tickets, signed codes, outbox, "no email, no charge", Mailpit link), `docs/deployment.md` (`Tickets__SigningKey`, `Email__*`, `Smtp__*`), `render.yaml` (env keys `sync: false` for SMTP), `.env.example`
- Create: `docs/adr/0004-ticket-email-outbox.md` (outbox vs inline vs queue; no email → refund; `NotSent` on the demo)

- [ ] **Step 1:** Write the docs.
- [ ] **Step 2:** `cd api && dotnet build -warnaserror && dotnet format --verify-no-changes && dotnet test`; web checks; rebuild the stack; one full purchase in the browser ending with the email in Mailpit — Expected: all green.
- [ ] **Step 3: Commit** `docs: block 4 tickets, ADR 0004`
- [ ] **Step 4:** Stop. Merge into `main` only when Portu asks; never push.
