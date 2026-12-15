# Mosaic API

The sync server of [Mosaic](https://git.techcraftsmen.net/artur-rios/mosaic-docs): it stores each account's
end-to-end encrypted vault, relays accounts to [Heimdall](https://git.techcraftsmen.net/artur-rios/heimdall-api),
pushes changes to the account's devices over SignalR, and, on the hosted service only, takes payments through
Paddle Billing. It never sees a passphrase, an unwrapped key or plaintext.

The requirements, use cases and operations of the whole product live in
[mosaic-docs](https://git.techcraftsmen.net/artur-rios/mosaic-docs); this repository's part is the server.

- .NET 10 and ASP.NET Core, layered as Domain, Application (Command, Query, Shared), Infrastructure (Data,
  Infrastructure) and Presentation (WebApi), on the `ArturRios.*` libraries.
- PostgreSQL through EF Core, snake_case names; encrypted contents on a storage volume.
- Device session tokens signed by the server; Heimdall for identities; Paddle for payments.

## Endpoints

| Endpoint | Port | Who | What |
| --- | --- | --- | --- |
| `GET /healthcheck` | 8080 | Anyone | `{"status":…,"checks":{"database":…,"storage":…}}`: `200` when both answer, `503` when one does not |
| `GET /api/about` | 8080 | Anyone | `{"version":"x.y.z"}` |
| `GET /api/server` | 8080 | Anyone | Whether the server takes payments, and its plans or its limits (UC-71); see [Plans](#plans) |
| `/hubs/sync` | 8080 | A device session | The SignalR hub; a connection joins its account's and its device's groups, and a full device's also its account's full devices' group, which is told `ItemsChanged`; every device of an account is told `VaultMoved` when its vault is moved away, `KeysChanged` when its keys are replaced, and `SubscriptionChanged` when its subscription changes (see [Subscriptions](#subscriptions)). Browsers pass the token as `?access_token=` |
| `POST /api/calendar-feed` | 8080 | A full device | The web version's pass-through to a subscribed calendar (UC-43): `{ address }` answers the feed as `text/calendar`, or a refusal saying why in `data.reason`. See [The calendar pass-through](#the-calendar-pass-through) |
| `GET /api/subscription` | 8080 | A full device | The account's subscription, scheduled change, first payment, vault deletion date and limits; see [Subscriptions](#subscriptions) |
| `POST /api/subscription/checkout` | 8080 | A full device | Starts Paddle's checkout for `{ plan, period }` (UC-72); see [Subscribing](#subscribing) |
| `POST /api/subscription/change/preview` | 8080 | A full device | When a change to `{ plan, period }` applies and what Paddle charges for it (UC-73); see [Changing the plan](#changing-the-plan) |
| `POST /api/subscription/change` | 8080 | A full device | Changes the plan to `{ plan, period }`, at once or at the renewal (UC-73) |
| `DELETE /api/subscription/change` | 8080 | A full device | Keeps the plan, clearing a scheduled change (UC-73 AF-04) |
| `POST /api/subscription/portal` | 8080 | A full device | Links to Paddle's customer portal for the account's paid subscription (UC-74); see [Managing billing](#managing-billing) |
| `POST /api/admin/grants` | 8080 | The Owner's full device | Grants the account an email names a plan, until a date or with no end (UC-77); see [Granting a plan](#granting-a-plan) |
| `POST /api/admin/grants/removal` | 8080 | The Owner's full device | Removes the account's grant: it ends now (UC-77) |
| `POST /api/paddle/notifications` | 8080 | Paddle | Paddle's notifications, verified by their `Paddle-Signature`, recorded once and applied to the account's subscription (UC-75); `404` when payments are off |
| `GET /metrics` | 9464 | Prometheus | Prometheus text format |
| `GET /internal/health` | 9464 | Monitoring | Every check, Heimdall's and (with payments) Paddle's included, with their durations; Heimdall down is `Degraded` |

The metrics port is told apart by the connection's local port, never by a header, and is never published.
Swagger UI is served at `/swagger` in the Local and Development environments.

## Configuration

The server reads `Environments/.env.<environment>` next to its assembly (falling back to `.env.local`) and the
process environment, which wins. Secrets come only from the host's protected environment, never from a committed
file. A normal start refuses to run while a setting is missing or wrong, and says which, never its value.

```bash
dotnet ArturRios.Mosaic.WebApi.dll --validate-configuration   # exit 0, or 1 with the list of problems
dotnet ArturRios.Mosaic.WebApi.dll --migrate                  # apply the migrations and exit
```

| Variable | Required | Default | Notes |
| --- | --- | --- | --- |
| `MOSAIC_DATA_CONNECTIONSTRING` | Yes | | PostgreSQL connection string (secret) |
| `MOSAIC_DATA_DATABASETYPE` | Yes | | `PostgreSql` |
| `MOSAIC_STORAGE_PATH` | Yes | | The volume holding encrypted contents; created when missing |
| `MOSAIC_HEIMDALL_BASE_URL` | Yes | | Heimdall's base URL, `http` or `https` |
| `MOSAIC_HEIMDALL_SCOPE_ID` | Yes | | The Mosaic scope's id in Heimdall (a GUID) |
| `MOSAIC_HEIMDALL_JWKS_URL` | Yes | | Heimdall's `/.well-known/jwks.json`: its ES256 public keys, the only keys that verify the tokens the server relays |
| `MOSAIC_HEIMDALL_TOKEN_ISSUER` / `MOSAIC_HEIMDALL_TOKEN_AUDIENCE` | Yes | | Heimdall's `HEIMDALL_AUTH_TOKEN_ISSUER` and `HEIMDALL_AUTH_TOKEN_AUDIENCE` |
| `MOSAIC_HEIMDALL_CALLER_KEY` | No | | One of Heimdall's `HEIMDALL_TRUSTED_CALLER_KEYS`, at least 32 characters, so Heimdall counts attempts per end user rather than per server (secret) |
| `MOSAIC_AUTH_SIGNING_KEY` | Yes | | Signs device session tokens: at least 32 printable characters, no spaces (secret) |
| `MOSAIC_AUTH_SIGNING_KEY_PREVIOUS` | No | | The retired key during a rotation, still accepted (secret) |
| `MOSAIC_AUTH_ISSUER` / `MOSAIC_AUTH_AUDIENCE` | Yes | | The tokens' `iss` and `aud` |
| `MOSAIC_AUTH_ACCESS_TOKEN_SECONDS` | No | `900` | 60 to 3600 |
| `MOSAIC_AUTH_RENEWAL_TOKEN_DAYS` | No | `30` | 1 to 365 |
| `MOSAIC_PAYMENTS_ENABLED` | No | `false` | `true` only on the hosted service; then every Paddle setting below is required |
| `MOSAIC_PADDLE_ENVIRONMENT` | With payments | | `sandbox` or `production` |
| `MOSAIC_PADDLE_API_KEY` | With payments | | Paddle API key (secret) |
| `MOSAIC_PADDLE_NOTIFICATION_SECRET` | With payments | | The notification destination's secret key (secret) |
| `MOSAIC_PADDLE_CLIENT_TOKEN` | With payments | | Public; answered in `GET /api/server`'s `checkout` for the web host's checkout page |
| `MOSAIC_PADDLE_PRICE_<PLAN>_<PERIOD>` | With payments | | Six prices: `SYNC`, `SYNCPLUS`, `SYNCPRO` × `MONTHLY`, `YEARLY` |
| `MOSAIC_PADDLE_SIGNATURE_TOLERANCE_SECONDS` | No | `5` | How old a notification's signed timestamp may be, 1 to 300 |
| `MOSAIC_PADDLE_TEST_API_URL` | No | | **End-to-end tests only.** The `http` or `https` address of a fake Paddle API the server calls instead of Paddle's. Honoured only in the `E2E` environment; in any other the server refuses to start |
| `MOSAIC_QUOTA_ACCOUNT_BYTES` | No | | Every account's storage quota in bytes, at least 1, on a server without payments; unset means no limit. Ignored with payments, where the plan's quota applies |
| `MOSAIC_QUOTA_ITEM_BYTES` | No | | The largest item a device may upload, in bytes, at least 1, on a server without payments; unset means no limit. Ignored with payments, where the plan's item limit applies |
| `MOSAIC_RATE_LIMIT_ADDRESS_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `20` / `60` | Anonymous endpoints, per address (IPv6 per /56) |
| `MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `5` / `300` | Anonymous endpoints, per target (an email, a code); account closures, vault passphrase changes, device removals and the owner's grants, per account |
| `MOSAIC_RATE_LIMIT_PADDLE_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `120` / `60` | Paddle's notification endpoint, per address |
| `MOSAIC_RATE_LIMIT_RENEWAL_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `120` / `60` | Session renewals, per address (IPv6 per /56), apart from the sign-ins' budget |
| `MOSAIC_RATE_LIMIT_SESSION_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `10` / `60` | Session renewals, per device session, from any address |
| `MOSAIC_RATE_LIMIT_PAIRING_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `120` / `60` | Pairing claims, per address (IPv6 per /56), apart from the sign-ins' budget |
| `MOSAIC_RATE_LIMIT_CLAIM_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `60` / `60` | Pairing claims, per pairing, from any address |
| `MOSAIC_RATE_LIMIT_CALENDAR_FEED_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `60` / `3600` | Fetches through the calendar pass-through, per account, from any of its devices |
| `MOSAIC_RATE_LIMIT_CHECKOUT_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `20` / `3600` | Checkouts started, per account, from any of its devices |
| `MOSAIC_RATE_LIMIT_PLAN_CHANGE_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `30` / `3600` | Plan changes previewed, made, or undone in Paddle, per account, from any of its devices |
| `MOSAIC_RATE_LIMIT_PORTAL_PERMIT_LIMIT` / `_WINDOW_SECONDS` | No | `20` / `3600` | Sessions of Paddle's customer portal, per account, from any of its devices |
| `MOSAIC_CALENDAR_FEED_MAX_BYTES` | No | `10485760` | The largest feed the calendar pass-through answers, after decompression: 1024 to 104857600 bytes (10 MiB by default, the installed apps' own bound) |
| `MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS` | No | `20` | How long one fetch through the calendar pass-through may take, its redirects and its body included: 1 to 120 |
| `MOSAIC_CALENDAR_FEED_TEST_HOSTS` | No | | **End-to-end tests only.** Host names the calendar pass-through reaches without checking their network, comma-separated. Honoured only in the `E2E` environment; in any other the server refuses to start |
| `MOSAIC_PAIRING_LIFETIME_SECONDS` | No | `600` | How long a pairing's QR code and code work, 60 to 3600 |
| `MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS` | No | `7` | How many days before a scheduled downgrade applies the devices are warned that the data no longer fits it, 1 to 60 (UC-73 AF-03) |
| `MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS` | No | `30` | How long an ended subscription's vault is kept before it is deleted, 1 to 3650 days, from the end of the period paid or of the grant, or from a refund of the first payment (UC-75, UC-76) |
| `MOSAIC_TRASH_RETENTION_DAYS` | No | `30` | How long the Trash keeps an item before the daily purge deletes it, 1 to 3650 days. The apps count 30 days down in their Trash, so another value makes their days left wrong |
| `MOSAIC_CORS_ORIGINS` | No | | The web version's origins, comma-separated: its own, and those of other servers' web versions that move a vault here or follow one moved here (UC-55) |
| `MOSAIC_TRUSTED_PROXIES` | No | | Reverse proxies (addresses or CIDR networks) whose `X-Forwarded-For` is believed |
| `MOSAIC_LOG_PATH` | No | `logs` | Rolling JSON log files, one per day |
| `MOSAIC_LOG_RETENTION_DAYS` | No | `30` | |
| `MOSAIC_METRICS_PORT` | No | `9464` | `0` turns metrics off; never published |

**With payments on, an account syncs only with a subscription that accepts uploads** (FR-BL-02): active, past due
while Paddle retries the payment, or cancelled until the end of the period paid, within its plan's limits. Otherwise
`PUT /api/items/{id}` is refused `402`, and the apps keep their changes on the device. When a subscription ends, the
server keeps the vault for `MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS` and then deletes it; see
[Ending a subscription](#ending-a-subscription).

Never logged: tokens, passwords, codes (pairing codes and secrets included), keys (sealed keys included), signatures, encrypted contents, request and response bodies of the
Heimdall and Paddle clients, Paddle notification bodies, and calendar addresses and feeds.

## Plans

`GET /api/server` tells the apps, and anyone else, what this server offers (UC-71). Its `data`:

```json
{
  "paymentsEnabled": true,
  "usdBeforeTax": true,
  "plans": [
    {
      "plan": "Sync",
      "storageBytes": 1073741824,
      "itemBytes": 52428800,
      "prices": [
        { "period": "Monthly", "usdCents": 400, "brlCents": 1990 },
        { "period": "Yearly", "usdCents": 4000, "brlCents": 19900 }
      ]
    }
  ],
  "limits": null,
  "checkout": { "environment": "sandbox", "clientToken": "test_…" }
}
```

With payments on, `plans` lists `Sync`, `SyncPlus` and `SyncPro` with the figures of the System Requirements
Document's §4.9.1, kept in one catalog (`PlanCatalog` in the Domain project); sizes count in powers of 1024 (1 GB is
1024³ bytes), as the apps show them, and US prices are before tax, which Paddle adds where it is due. With payments off,
`plans` is empty and `limits` gives `quotaBytes` and `itemBytes` from `MOSAIC_QUOTA_ACCOUNT_BYTES` and
`MOSAIC_QUOTA_ITEM_BYTES`, `null` for no limit. The answer is the configuration's: it reads no database, never calls
Paddle and never shows Paddle's price identifiers. Caches may keep it five minutes. Like `/api/about`, it is not rate
limited. With payments on, `checkout` gives `MOSAIC_PADDLE_ENVIRONMENT` and `MOSAIC_PADDLE_CLIENT_TOKEN`, both public,
for the web host's checkout page (see [Subscribing](#subscribing)); `null` with payments off.

## Subscriptions

With payments on, Paddle's notifications (`POST /api/paddle/notifications`, UC-75) keep each account's subscription.
A notification is applied only when its `Paddle-Signature` verifies (HMAC-SHA256 of `ts:body` under
`MOSAIC_PADDLE_NOTIFICATION_SECRET`, its timestamp within `MOSAIC_PADDLE_SIGNATURE_TOLERANCE_SECONDS`), and only once
by its notification id: a repeat is answered `200` and changes nothing.

- **The account** is the one the checkout named in Paddle's `custom_data` as `mosaic_account_id`, the account's public
  identifier; Paddle copies it from the checkout to the transaction and the subscription. Without it, a notification
  applies to the account that already holds its Paddle subscription. A notification for an account the server does
  not know (or that closed) is recorded, changes nothing and is answered `200`.
- **The plan and period** come from the subscription's price, matched against the six `MOSAIC_PADDLE_PRICE_*`. A price
  the server does not know is recorded, changes nothing and logs a warning.
- `subscription.created` and `.activated` make it active, with its plan, period, period end and Paddle's subscription
  and customer; `.updated` follows Paddle's plan, period, status and period end; `.past_due` marks it past due
  (uploads go on); a cancellation, scheduled or done, shows it `Cancelled` until the end of the period paid.
  `transaction.completed` records the first payment (when, and which transaction) and whether the last one was made
  with Pix, and makes a subscription whose `subscription.created` has yet to arrive active already.
- **A full refund of the first payment**, approved within 14 days of it (`adjustment.created` or `.updated`), ends the
  subscription at once and starts the vault's retention (`MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS`); the server then
  asks Paddle to cancel the subscription at once (`POST /subscriptions/{id}/cancel`, `effective_from: immediately`).
  If Paddle cannot be reached, the subscription stays marked and the daily `subscription-end` job asks again. Any
  other refund changes nothing.
- **Order**: Paddle does not deliver in order. A notification older than the last one applied (`occurred_at`) is
  recorded and skipped, and the first payment's details are only ever filled in, never replaced.

A change the apps show is told to every device of the account over the hub as `SubscriptionChanged`:

```json
{ "subscription": { "source": "Paddle", "plan": "SyncPlus", "period": "Monthly", "status": "Active", "active": true,
  "currentPeriodEndsAt": "2027-01-15T12:00:00+00:00", "scheduledChange": null, "paysWithPix": false } }
```

`status` is `Active`, `PastDue`, `Cancelled` or `Ended`; `active` says whether uploads are accepted;
`scheduledChange` is `{ plan, period, effectiveAt, excessBytes }` while a plan change waits for the renewal
(see [Changing the plan](#changing-the-plan)).
`GET /api/subscription` (a full device; `403` from an agent device; never cached) answers the same `subscription`
(`null` without one) with `paymentsEnabled`, `firstPaidAt`, `vaultDeletesAt`, `vaultDeletedAt` and
`limits: { storedBytes, quotaBytes, itemBytes }`. Neither shows any of Paddle's identifiers. A subscription past its
end shows `Ended` from that instant, with the deletion date the daily job will set, before the job runs (see
[Ending a subscription](#ending-a-subscription)).

Closing an account with a live Paddle subscription asks Paddle to cancel it at once first; Paddle unreachable makes
the closure `503` with nothing deleted.

## Ending a subscription

A subscription ends (UC-76) when it is cancelled and its period paid is over, when a grant's end date passes, or when
the first payment is refunded (UC-75). A past-due subscription is not ended by the server: it stays past due, accepting
uploads, until Paddle cancels it, which then ends it as a cancellation. One rule decides "past its end", at the same
instant, for what `GET /api/subscription` shows, for whether uploads are accepted, and for the daily jobs:

- **The daily `subscription-end` job** marks each subscription past its end `Ended` and sets the account's vault
  deletion date: the end plus `MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS`, the date `vaultDeletesAt` showed already. A
  renewal or a new subscription saved at the same moment wins, and the job leaves it. Every device is told
  `SubscriptionChanged`. From then on uploads are refused `402`; the feed, the downloads and `GET /api/vault` stay
  served, so a device can move the vault elsewhere (UC-55), and subscribing again clears the date (AF-01).
- **The daily `ended-vault-deletion` job** deletes, once the date has passed, the account's items with their
  revisions, its content keys (and with them every key sealed to its devices), its vault envelopes, sealed vault keys,
  pairings and key replacement claims, and its stored contents; the account's stored total becomes 0. It checks the
  subscription again in the same transaction, so a subscription saved one instant earlier wins. The account stays,
  with its devices and sessions, its identity link, the former devices of a move and a recorded move, and its
  revision counter, so a device's cursor stays valid. Contents the volume failed to erase are erased again on the
  next runs while the subscription stays ended. Both jobs log counts only.

After the deletion `GET /api/vault`, `GET /api/keys` and `GET /api/changes` answer `410` with
`errors: ["The server deleted this vault after its subscription ended. …"]` and `data.vaultDeletedAt`, every device
alike (a vault moved elsewhere answers its move first); `GET /api/subscription` shows `vaultDeletedAt`. A device that
holds the vault uploads it again with `POST /api/vault`, as a vault is created, once a subscription accepts uploads
(`402` before), sending `vaultKeyVersion`, the vault key version it holds, which the vault keeps (the server keeps no
version of a deleted vault, so it takes the device's; a new vault always starts at 1). A `POST /api/vault` that names
no version is a device creating a new vault, and is answered `410` as above, so it never takes the place of the vault
the other devices hold; signing in to such an account answers `hasVault: true`, so a new device joins rather than
creates. The first upload wins; another device's is `409`, as for any vault that exists. Without a device that holds
the vault, nothing brings it back: closing the account (UC-08) and signing in again is the only way to an empty vault. Agent devices' projects went with the content keys: the User gives
them their projects again from a full device (UC-60).

## Subscribing

`POST /api/subscription/checkout` (a full device; never cached) starts a checkout for a plan (UC-72). Its body is
`{ "plan": "SyncPlus", "period": "Monthly" }`, the names `GET /api/server` lists. The server asks Paddle for a
transaction of the plan's price (`POST /transactions`) whose `custom_data` holds the account's public identifier as
`mosaic_account_id`, and nothing else about the account, and answers:

```json
{ "transactionId": "txn_01hv8wptq8987qeep44cyrewp9", "checkoutUrl": "https://<web host>/checkout?_ptxn=txn_01hv8wptq8987qeep44cyrewp9" }
```

`checkoutUrl` is Paddle's, the account's default payment link with `_ptxn`; the app opens it, and the card or Pix is
entered in Paddle's checkout alone. The subscription itself arrives later, by Paddle's notifications (see
[Subscriptions](#subscriptions)). Refusals: `404` with payments off; `403` from an agent device; `400` for a plan or
period the server does not sell (names are exact); `409` while the account's subscription is live (active, past due,
or cancelled before its period ends) or a grant is (a live subscription changes its plan instead); `429` with
`Retry-After` past `MOSAIC_RATE_LIMIT_CHECKOUT_*`; `503` when Paddle cannot be reached or refuses. A subscription
that has ended may be subscribed again. `mosaic.billing.checkouts` counts the checkouts by outcome.

Changing the plan of a live subscription is `POST /api/subscription/change` (see
[Changing the plan](#changing-the-plan)).

**Owner task.** In Paddle (Checkout › Checkout settings), set the **default payment link** to the web version's
checkout page, `https://<web host>/checkout`, and, for the live environment, have that domain approved. The page
opens Paddle's checkout with `GET /api/server`'s `checkout` values.

Should two checkouts both be paid, the second Paddle subscription is not applied: the server logs a warning with
both Paddle subscription identifiers and counts `duplicate-subscription` in `mosaic.paddle.notifications`, so the Owner
cancels and refunds it in Paddle.

The end-to-end tests run a fake Paddle API in a container: they start the server with `ASPNETCORE_ENVIRONMENT=E2E`
and `MOSAIC_PADDLE_TEST_API_URL` naming it. The server honours the setting in that environment alone, refuses to start
with it in any other, and logs a warning when it is in use.

## Changing the plan

A full device changes the plan of an active paid subscription (UC-73) with `{ "plan": "SyncPro", "period": "Yearly" }`,
the names `GET /api/server` lists; `POST /api/subscription/change/preview` first says what the change would do, and
`POST /api/subscription/change` makes it. Neither is cached.

- **A change that makes nothing smaller applies at once** (a bigger plan, or monthly to yearly): Paddle is asked
  (`PATCH /subscriptions/{id}`, `prorated_immediately`, `on_payment_failure: prevent_change`) to charge the difference
  for the rest of the period, and keeps the change only if it is paid. The answer is `when: "Now"`; the plan itself
  changes when Paddle's notification arrives (UC-75), as at checkout. A declined payment is `402` and changes nothing.
- **A change that makes anything smaller waits for the renewal** (a smaller plan, or yearly to monthly, even to a
  bigger plan), and so does **any change paid with Pix**: Pix Automático authorizes one amount, so nothing can be
  charged at once, and at the renewal Paddle asks the User to authorize the new amount with Pix; until they do, the
  subscription shows as past due. The server keeps the change (`when: "Renewal"`, `effectiveAt`, and the subscription
  with its `scheduledChange`), and the devices are told `SubscriptionChanged`. Paddle has no plan change at renewal,
  so the daily `scheduled-change` job tells it within three days of the renewal: `PATCH /subscriptions/{id}` with the
  new price and `do_not_bill`, and the renewal date kept when the period changes. A change scheduled that close to
  the renewal is told at once, and is refused `409` (`renewal-in-progress`) if Paddle is renewing it already. Paddle's
  notification of the new price before the renewal keeps the plan paid for; the renewal applies it. Should the
  renewal still bill the old price, the change moves to the next renewal, with a warning in the log and
  `renewal`/`missed` in `mosaic.billing.plan_changes`.
- **A downgrade the data does not fit is refused** `409` (`data-too-large`) with `storedBytes`, `quotaBytes` and
  `excessBytes`, the least to delete first (AF-02). Should the data outgrow a scheduled downgrade,
  `scheduledChange.excessBytes` says how much to delete from `MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS` before the
  renewal, and the daily `downgrade-warning` job tells the devices `SubscriptionChanged` (AF-03); the smaller plan
  applies at the renewal anyway, and uploads are refused until the data fits.
- **Keeping the plan** is `DELETE /api/subscription/change` (AF-04): a change Paddle was not told of is cleared; one
  it was told of is undone in Paddle first (the current price again, `do_not_bill`), and Paddle's earlier
  notification of the new price is then skipped as older. Nothing scheduled answers the same.

The preview answers:

```json
{ "plan": "SyncPro", "period": "Monthly", "when": "Now", "effectiveAt": null,
  "chargeNow": { "amountMinor": 467, "currency": "USD", "at": null },
  "renewal": { "amountMinor": 1500, "currency": "USD", "at": "2027-01-15T12:00:00+00:00" }, "refusal": null }
```

Amounts are Paddle's, tax included, in the subscription's currency's lowest denomination; `chargeNow` is `null` when
nothing is charged now. A refusal answers `data.refusal: { message, code, storedBytes, quotaBytes, excessBytes }`:
`400` `plan-invalid` for a plan or period the server does not sell; `409` for `no-paid-subscription`, `grant`,
`subscription-past-due`, `subscription-cancelled`, `change-scheduled` (keep the plan first), `plan-current`,
`data-too-large` and `renewal-in-progress`; `402` `payment-declined`; `503` `paddle-unavailable` when Paddle cannot be
reached or refuses. Also `404` with payments off, `403` from an agent device, and `429` with `Retry-After` past
`MOSAIC_RATE_LIMIT_PLAN_CHANGE_*` (30 an hour), which every preview, change and undoing in Paddle spends.
`mosaic.billing.plan_changes` counts them by operation and outcome.

**Owner task.** Paddle's documentation does not say whether `do_not_bill` keeps `next_billed_at` when the billing
period changes. Before taking payments, check it once in the sandbox: schedule a yearly to monthly change, let the
`scheduled-change` job tell Paddle (or move the renewal within three days), and confirm in the subscription that the
`items` show the monthly price, `next_billed_at` is still the yearly renewal, and nothing was billed.

## Managing billing

`POST /api/subscription/portal` (a full device, no body; never cached) opens Paddle's customer portal for the
account's paid subscription (UC-74), where the User updates the payment method, downloads invoices or cancels. The
server asks Paddle for a portal session (`POST /customers/{customer_id}/portal-sessions` with
`{ "subscription_ids": ["sub_…"] }`), sending Paddle's own identifiers of the customer and the subscription and
nothing else, and answers its links:

```json
{ "overview": "https://customer-portal.paddle.com/cpl_…?action=overview&token=pga_…",
  "cancel": "https://customer-portal.paddle.com/cpl_…?action=cancel_subscription&subscription_id=sub_…&token=pga_…",
  "updatePaymentMethod": "https://customer-portal.paddle.com/cpl_…?action=update_subscription_payment_method&subscription_id=sub_…&token=pga_…" }
```

`cancel` and `updatePaymentMethod` are `null` when Paddle answered none for the subscription. Each link carries a token
that lets its holder into the customer's portal until Paddle expires it: the server never logs or stores them, and
the apps open them at once. A link is taken only when it is `https` on Paddle's portal hosts,
`customer-portal.paddle.com` or `sandbox-customer-portal.paddle.com`, without credentials and at most 4096 characters;
an overview on any other host is answered `503`, and the log names its host alone (*Paddle answered a customer portal
link on an unexpected host …*). What the User does in the portal reaches the server as Paddle's notifications
(UC-75): a cancellation there is scheduled by Paddle for the end of the period, and the subscription shows as
`Cancelled`, still accepting uploads, until then (AF-01).

The subscription must be Paddle's and live: active, past due, or cancelled within the period paid. Refusals: `404`
with payments off; `403` from an agent device; `409` without a paid subscription to manage (none, a grant, or one that
ended); `429` with `Retry-After` past `MOSAIC_RATE_LIMIT_PORTAL_*` (20 an hour); `503` when Paddle cannot be reached,
refuses, or answers no usable overview. `mosaic.billing.portal_sessions` counts them by outcome.

**Owner task.** Paddle's documentation shows only the live portal's host, `customer-portal.paddle.com`; the sandbox's,
`sandbox-customer-portal.paddle.com`, is inferred from Paddle's other sandbox hosts. Before the hosted service opens,
open the customer portal once from the app against the sandbox, and confirm the host of the link it opens. Should
Paddle use another, the server answers `503` and logs that host, and the hosts above change with it (here, and in the
apps' opener).

## Granting a plan

The server's owner, the Scope Admin who owns Heimdall's Mosaic scope, grants a plan for free (UC-77, FR-BL-11).

**Signing in as the owner.** The owner's account is an ordinary one, with a vault, devices and sync, opened by a
sign-in the owner chooses: `owner: true` on `POST /api/auth/login` and on its `POST /api/auth/2fa/verify`. The server
then relays the sign-in to Heimdall without a scope, as Heimdall signs administrators in, and accepts only a token of
a Scope Admin owning Mosaic's scope; a Scope Admin of another scope, a System Admin, or a User's token on that path is
answered `401` as wrong credentials, and logged by its kind alone. A User's sign-in that fails is never retried as the
owner's. There is no Google path for the owner: `owner: true` on `POST /api/auth/google` is `400`. With `owner: true`,
`POST /api/auth/password-recovery` asks Heimdall without a scope too; Heimdall emails an administrator a link to its
own reset page, not the web version's, and the answer says so.

**Granting.** `POST /api/admin/grants` takes `{ email, plan, endsAt?, password }`: `plan` is `Sync`, `SyncPlus` or
`SyncPro`, and `endsAt` a future instant, or none for a grant with no end. The account is the one that keeps the email
(the copy taken at its last sign-in, compared ignoring case). It then has the plan as an active `Grant` subscription
that accepts uploads, its vault deletion date is cleared, and its devices are told `SubscriptionChanged`. A grant
replaces a grant's plan and end, and takes the place of a paid subscription that ended (one Paddle has yet to confirm
it stopped billing is cancelled in Paddle first; `503` `paddle-unavailable` when Paddle cannot be reached, and nothing
is granted). The answer is the subscription as the devices see it, and `replaced`: `None`, `Grant` or `Subscription`.

**Removing.** `POST /api/admin/grants/removal` takes `{ email, password }` and ends the account's grant now, the one
way any subscription ends ([Ending a subscription](#ending-a-subscription)): uploads stop, the answer has
`vaultDeletesAt`, and the devices are told. A grant whose end date passes ends the same way, through the daily job.

**The owner's re-authentication.** Both need a full device's session, and on top of it, on every request, the
owner's password in the body: the server signs in to Heimdall without a scope under the email the calling account
keeps, and goes on only when Heimdall answers a token of a Scope Admin owning Mosaic's scope whose identity is that
account's. The token is then dropped; nothing is stored, and the device's session alone grants nothing, so a device
left signed in cannot. With two-factor authentication Heimdall's challenge comes back as `200` with
`requiresTwoFactor`, `challengeToken` and `twoFactorMethods`, and the same request is sent again with
`{ challengeToken, code }` or `{ challengeToken, recoveryCode }` instead of the password. Each attempt spends the
account's `MOSAIC_RATE_LIMIT_TARGET_*` budget (5 in 5 minutes) before Heimdall is asked; Heimdall's lockout applies
on top.

**Refusals** name their code in `data.refusal.code`: `400` for a plan, end, email or re-authentication that cannot be
(`plan-invalid`, `grant-end-past`, `email-invalid`, `reauthentication-invalid`); `403` from an agent device
(`agent-device-refused`), for a wrong password or code (`credentials-wrong`, `code-wrong`, `challenge-expired`; never
`401`, which would read as the device's session ending), and for a caller who is not the owner (`not-owner`); `404`
with payments off, or for an email no account keeps (`account-not-found`, and nothing more); `409` while the account
pays through Paddle, active, past due or cancelled within its period (`paid-subscription-live`: it must be cancelled
first), when two accounts keep the email (`email-ambiguous`), and for a removal without a grant (`no-grant`); `429`
with `Retry-After`; `503` when Heimdall cannot be reached (`grant-unavailable`). The log says what was granted, until
a date or with no end, and what it replaced, never to whom; `mosaic.billing.grants` counts grants and removals by
outcome. A Paddle notification of the paid subscription a grant replaced, telling of its cancellation afterwards,
leaves the grant as it is.

## Heimdall's Mosaic scope

The server relays every account request to Heimdall in one scope, which its administrator creates once per
Heimdall (the hosted one, or a self-hoster's own), with these settings:

| Setting | Value |
| --- | --- |
| Name | `Mosaic` |
| Owner | The service's owner |
| Registration mode | `InviteOnly`: a new account needs an invitation code |
| Google Sign-In | Enabled |
| Password-reset link base (`PasswordResetUrl`) | The web version's password-reset page, such as `https://<web host>/reset-password` |
| Invitation link base (`RegistrationInvitationUrl`) | The web version's invitation page, such as `https://<web host>/invitation` |

The installed apps open the same links themselves (deep links), so both bases point at the web version. Its id
goes into `MOSAIC_HEIMDALL_SCOPE_ID`.

Heimdall accepts a Google ID token only when it was issued to one of the client ids in its
`HEIMDALL_GOOGLE_CLIENT_IDS`: list there the Google OAuth clients the apps are built with, the web client
(`VITE_GOOGLE_CLIENT_ID`, which the Android app also uses) and the desktop client (`VITE_GOOGLE_DESKTOP_CLIENT_ID`,
for the Windows and Linux apps and the CLI), beside the ids of the other apps that Heimdall serves.

Until Heimdall offers an identity-status endpoint for applications, renewal does not re-check the identity; see
UC-05. A device session is renewed with its renewal token (`POST /api/sessions/renew`) without asking Heimdall
whether the identity is still an active User or Scope Admin of the scope (FR-AC-11), so a device stays signed in
after its identity is deleted, leaves the scope, changes role or has its processing restricted, until its renewal
token expires (`MOSAIC_AUTH_RENEWAL_TOKEN_DAYS`) or the session ends in Mosaic. The check sits behind one interface
(`IIdentityStatusChecker`), whose registered implementation, `UncheckedIdentityStatusChecker`, answers "not checked".

Each sign-in (registration, password, two-factor and Google alike) copies the identity's name and email to its
Mosaic account, so `GET /api/accounts/me` can show them (UC-07) while Mosaic keeps no Heimdall token. With the token
the sign-in just returned, the server reads the identity's own record, which Heimdall lets anyone read: a person's at
`GET /api/persons/{id}`, a Google User's at `GET /api/scopes/{scopeId}/google-users/{id}`. A copy changes only at the
next sign-in, and goes with the account. A read that fails or exceeds the Heimdall client's timeout does not hold up
the sign-in: the account keeps the name and email it had (none, for an account opened before this and not signed in
since), and the log says only how the read failed.

Signing out (`DELETE /api/sessions/current`) ends the device's session in Mosaic, which is what stops its tokens
working; it does not relay a Google identity's sign-out to Heimdall yet (FR-AC-13). Heimdall's Google sign-out
(`POST /api/auth/google/sign-out`) takes only the person token Heimdall issued at that sign-in, which lasts an hour
and which Mosaic lets go of once the device is signed in; Mosaic has no credential Heimdall would accept instead,
and does not record which identities are Google ones. Under Heimdall's stateless tokens that endpoint revokes
nothing anyway: it confirms the caller is a live Google User and answers that the token may be discarded. The relay
sits behind one interface (`IGoogleSignOutRelay`), whose registered implementation, `UnrelayedGoogleSignOut`, sends
nothing.

Closing an account (`DELETE /api/accounts/me`, UC-08) re-authenticates through Heimdall's own sign-in, since
Heimdall offers applications no other way to confirm a person: its re-authentication of sensitive actions (FR-AU-13
there) checks a password under the person's bearer token, which Mosaic does not keep. The password goes to
`POST /api/auth/login` under the email the account last copied (an account without one asks to sign in again first),
and its two-factor challenge comes back to the same endpoint with its code; a Google identity sends a new Google ID
token. The token Heimdall answers must name the account's identity. An identity whose processing is restricted is
answered with a subject-rights-only token, which Heimdall issues so the person can still exercise their
data-protection rights; erasing their Mosaic data is one of them, so the closure, and only the closure, reads it
(`IHeimdallTokenReader.ReadSubjectRightsAsync`): genuine as a full token is (signature, lifetime, issuer), under the
audience `MOSAIC_HEIMDALL_TOKEN_AUDIENCE` plus `.subject-rights` exactly, with Heimdall's `subjectRightsOnly` mark and
no other token's. It claims no scope, so its identity having this account is what admits it. Cancelling the Paddle subscription goes through
`ISubscriptionCanceller`: `PaddleSubscriptionCanceller` with payments on, `NoSubscriptionCanceller` (nothing to cancel)
without them. Erasing the stored contents waits on a later use case, behind `IAccountContentEraser`, whose registered
`NoStoredContentEraser` does nothing yet. The records go in one statement: every
table that belongs to an account cascades from its row, which a test of the model enforces for each table added.
The live connections are closed from this server's memory (`SyncHubConnections`), which holds them all while the
server runs as one instance.

Removing a device (`DELETE /api/devices/{id}`, UC-14) ends its session and revokes the keys sealed to it, then tells
its live connections `DeviceSignedOut` and closes them, from the same memory. The keys it held stay usable by
whoever kept a copy until they are replaced (FR-VK-19, FR-VK-20, UC-59): the server records which keys are due in
`pending_key_replacement` (never a key), the vault key and each content key the vault keeps for a full device, its
projects' keys for an agent device, and `GET /api/devices` tells every full device of the account. A device's last activity (`lastActiveAt`) is recorded when it renews its session and when it
connects to the sync hub, at most once every five minutes, so it is right to within an access token's lifetime
without a write per request.

A removed device's row stays, and so do the revisions it signed. The removal records the last number of the
account's revision sequence on the device (`removed_at_revision`), in its own transaction, and `GET /api/devices`
answers every device, agent devices included, with `removedSigners`: each device off the list that signed an item's
current revision, with its signing key and `removedAtRevision`. The devices accept such a device's signature on
revisions numbered up to that bound and reject any after it (UC-15 AF-08), so an item it wrote last stays readable.
A session that ended otherwise (signed out, found ended at renewal) records no number: the last current revision the
device signed bounds it.

## Replacing keys

After a removal, a full device replaces the keys the removed device held (UC-59). One device does it at a time: it
claims the replacement (`PUT /api/keys/replacement-claim`), holds the claim for two minutes and renews it while it
works, and releases it at the end (`DELETE`); a claim left to expire is taken by the next full device that asks.
`GET /api/devices` answers the claim to every full device, with the keys due (`contentKeyIds`, no successor yet) and
those being retired (`retiringKeyIds`, a successor stored).

After a full device's removal the device replaces the vault key with `PUT /api/vault/envelopes`: both envelopes,
every content key wrapped again by the new vault key, a successor for each key due, and the new vault key sealed to
every remaining full device and each successor to the agent devices that held the key it replaces. It is stored in
one transaction over the vault key version the device read (`vault_key_version` on the envelopes), so of two
replacements only one is stored; the devices then read the new version and their sealed keys with `GET /api/keys`,
told `KeysChanged` on the sync hub. After an agent device's removal only its projects' keys are due: the device stores
each successor with `PUT /api/keys/{id}` and `replaces`, and seals it to the other agent devices with
`PUT /api/devices/{id}/keys`.

A replaced key takes no upload: the devices re-encrypt with its successor what it encrypts, and the device
replacing retires it with `DELETE /api/keys/{id}` once no item kept is encrypted with it, an item in the Trash, a
history entry, a comment or a conflict copy included, as each is an item of its own; until then the answer is 409.
A retired key's wrapped bytes are erased and the keys sealed of it deleted; its row stays for the tombstones that name
it. The server keeps only an item's current revision, so no earlier revision is left encrypted with a retired key.

## Changing an agent device's projects

A full device changes an agent device's projects (UC-60). It gives a project with `PUT /api/devices/{id}/keys`: the
project's current key sealed to the agent device alone, with no claim, as no key is replaced. The agent then reads
the project's items with the rest of its feed, older ones too, as it reads it from the start again. It takes a project
with `DELETE /api/devices/{id}/keys/{keyId}` (`{ deviceId, keyId, removed, keyReplacement }`): the key sealed to the
device is deleted, with those of the keys it replaced, and the key is recorded as due, so the full device replaces it
at once as after an agent device's removal, sealing the successor only to the devices that keep the project. From
then on the server sends the agent none of the project's items and refuses its uploads to it (403). Both are saved
under the replacement's claim for that moment, released in every case, so they never race a replacement: while
another device holds it, the answer is 409 with the holder and nothing changes; a claim the caller already held stays
held. A project already taken answers `removed: false`. An agent device keeps at least one project (409: the device
is removed instead, UC-14); a key replaced meanwhile is 409, a full device named 400, an agent device calling 403, an
unknown or removed device 404, and a failure partway 503 with nothing changed. The account's devices are told
`KeysChanged`.

## Moving the vault

A full device moves its account's vault to another remote (UC-55): another Mosaic server, a device of its own, and
later a folder, Dropbox or OneDrive. The server is on both ends of such a move.

As the new remote, the moving device creates the vault here with `POST /api/vault` as a new vault is created, around
the same vault key and content keys, and carries `formerDevices`: the old remote's devices, removed signers
included, each with its identifier there, its kind, its name (none for a removed one) and its signing key. They are
stored with the vault, only then, and `GET /api/devices` answers them as `formerDevices` to every device. The moving
device signs in here as a new device and signs every item's revision again, so an item revision signed by a former
device is never accepted; the history entries and comments the former devices signed are, with these keys. A former
device's identifier cannot be one of the account's own devices.

As the old remote, the server records the move (`PUT /api/vault/move`, a full device only, whatever the
subscription), once: the same move again answers the same record, another one is 409. It tells the account's devices
`VaultMoved` on the sync hub, and from then on answers `GET /api/changes` and every write of the vault (uploads,
permanent deletions, new content keys, a passphrase change, opening a pairing) with 410 and `data.moved`, so a device
that was offline learns of it at its next sync. `GET /api/vault/move` answers where it went. Reads stay served, so a
device keeps reading its items until it joins the new remote.

A move never deletes the old copy: the vault, its items and its devices stay on this server until the account is
closed (UC-08). Moving back to a server account that still holds the old
vault is therefore refused, as that account already has a vault (UC-55 AF-01), until that vault or that account is
closed there.

A web version reaches another server only during a move: moving the vault to it, going on with that move, or
following a move made elsewhere. The browser lets it do so only when that server allows the web version's origin in
`MOSAIC_CORS_ORIGINS`: a server that takes in vaults moved from another server's web version lists that web
version's origin there (for example `https://mosaic.example.com,https://web.other-server.example`). Without it, the
web version cannot tell the refusal from no answer, and says to allow its origin or to use the desktop app or the
CLI, which reach any server.

## The calendar pass-through

The web version cannot fetch a subscribed calendar itself, so it asks the server: `POST /api/calendar-feed` with
`{ "address": "https://…" }` (UC-43, FR-CA-11). The installed apps and the CLI fetch their calendars directly and never
use it. The server sees the feed in transit and keeps nothing of it: neither the address nor the feed is logged or
stored, and the answer carries `Cache-Control: no-store`.

- Only a full device signed in may use it: an agent device is refused `403`, a call without a token `401`.
- Only an absolute `http` or `https` address is fetched: anything else (`webcal:`, `file:`, a relative address) is
  `400` with `data.reason` `address-invalid`.
- Each fetch spends one of the account's `MOSAIC_RATE_LIMIT_CALENDAR_FEED_*` budget (60 an hour), from any of its
  devices; past it, `429` with `Retry-After`.
- It reaches the public internet only. Every connection, the first and each redirect's, resolves its host once,
  refuses it when any of its addresses is private, loopback, link-local, carrier-grade NAT, documentation,
  benchmarking, multicast, reserved or otherwise not globally reachable (IPv4 and IPv6, IPv4-mapped and NAT64
  addresses judged by the IPv4 address they carry), and connects to the address it checked, so a DNS answer that
  changes in between cannot slip a private address through. It uses no proxy and sends no cookie. Refused: `422`
  `address-not-public`.
- It follows at most 3 redirects, to `http` or `https` addresses only (`502` `too-many-redirects`; a redirect
  elsewhere is `502` `unreachable`).
- It reads at most `MOSAIC_CALENDAR_FEED_MAX_BYTES` (`502` `too-large`) within
  `MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS` for the whole fetch (`504` `too-slow`).
- A calendar server that cannot be reached is `502` `unreachable`; one that answers an error is `502` `error-status`
  with its status in `data.status`.

The `502` and `504` answers carry `data.reason`, so the app tells the calendar's failure from a reverse proxy's own
`502` or `504`, which says the server is down. `mosaic.calendar.feeds` counts the fetches by outcome.

The end-to-end tests serve their calendar from a container on their own private network, which the check would refuse.
They run the server with `ASPNETCORE_ENVIRONMENT=E2E` and name that container's host in
`MOSAIC_CALENDAR_FEED_TEST_HOSTS`; the server honours the setting in that environment alone, refuses to start with it
in any other, and logs a warning when it is in use.

## Build and test

Requires the .NET 10 SDK (`global.json`) and, for the functional tests, Docker: they start PostgreSQL through
Testcontainers.

```bash
cd src
dotnet build ArturRios.Mosaic.sln
dotnet test ArturRios.Mosaic.sln --filter "Category=Unit"
dotnet test ArturRios.Mosaic.sln --filter "Category=Functional"
```

To run it from source, put the settings in `src/Presentation/ArturRios.Mosaic.WebApi/Environments/.env.local`
(ignored by git), then `dotnet run --project src/Presentation/ArturRios.Mosaic.WebApi -- --migrate` once and
`dotnet run --project src/Presentation/ArturRios.Mosaic.WebApi`.

CI (Jenkins, through `yggdrasil.yml`) runs two checks, which also run on a machine of your own:

- `test` (`ci/test.sh`): the helper scripts' tests, the vulnerability scan, `dotnet format`, the build, the
  pending-migrations check, every test, and the coverage report with its 90% merged line minimum
  (`scripts/coverage.py`).
- `docker` (`ci/docker.sh`): the image still builds.

## Self-hosting

`deploy/self-host/` runs the server next to Heimdall and PostgreSQL, with payments off:

```bash
cd deploy/self-host
cp .env.example .env     # fill in every value marked "Set"
docker compose up -d postgres heimdall
# create the Mosaic scope in Heimdall (above), put its id in .env as MOSAIC_HEIMDALL_SCOPE_ID, then:
docker compose up -d
```

Neither image is published to a registry: `docker compose build` builds Mosaic's from this checkout (check out a
release's tag to run that release) and Heimdall's from its repository, at the branch or tag `HEIMDALL_SOURCE` names
(`main`, its latest release, by default). The server's image applies its migrations before it
starts (`MOSAIC_RUN_MIGRATIONS=false` skips that). Put a reverse proxy with TLS in front of port 8080 and list it in
`MOSAIC_TRUSTED_PROXIES`. Back up PostgreSQL and the `mosaic-storage` volume together:
[docs/operations/backup-and-restore.md](docs/operations/backup-and-restore.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and [CHANGELOG.md](CHANGELOG.md).

## License

[Artur Rios Attribution License](LICENSE).
