# Changelog

All notable changes to the Mosaic API are recorded in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.2.0] - 2026-12-24

### Changed

- A checkout carries the account's email when Heimdall verified it, as heimdall-api's does. Moneta's checkout then
  shows it and it cannot be changed, and a customer Moneta already knows by it pays without being sent a code. Before,
  the checkout had no email: the customer typed any address, and one that was already a Moneta customer's was sent a
  code first. Mosaic now keeps whether Heimdall verified the account's email, read at each sign-in (migration
  `AccountEmailVerified`); an account that has not signed in since keeps the old checkout until it does.

## [1.1.0] - 2026-12-23

### Added

- `MOSAIC_CLOUDFLARE_PROXIED`: behind Cloudflare, the caller is the visitor Cloudflare reports, the entry of
  `X-Forwarded-For` before Cloudflare's own address, as heimdall-api and moneta-api read it. Before, every visitor was
  counted as the Cloudflare address that served them, which unrelated visitors share, by the rate limits and in the
  address named to Heimdall with the caller key.

### Security

- With no `MOSAIC_TRUSTED_PROXIES`, `X-Forwarded-For` is no longer read at all. Before, empty lists made ASP.NET
  Core believe it from any caller, who could then choose the address its rate limits counted.

### Changed

- The hosted service's Compose file no longer marks `DB_USER` and `DB_PASSWORD` as required in the fallback it
  assembles when `MOSAIC_DATA_CONNECTIONSTRING` is not set, so yggdrasil's `ygg setup` stops listing them as missing
  where the connection string is set. Set them when the connection string is not.

## [1.0.0] - 2026-12-22

### Added

- The server's foundation: the ASP.NET Core solution, its configuration with `--validate-configuration`
  and `--migrate`, device session tokens, the sync hub at `/hubs/sync`, the Heimdall client,
  the content storage volume, rate limits, the daily job scheduler, `/healthcheck`, `/api/about`, the
  private metrics port with `/metrics` and `/internal/health`, and the payment provider's events endpoint.
- The Docker image and the self-hosting Compose file (`deploy/self-host/`), with Heimdall and PostgreSQL.
- The backup and restore procedure (`docs/operations/backup-and-restore.md`).
- The hosted service's Compose file (`docker-compose.yml`), which yggdrasil deploys to development, homologation
  and production, forwarding every `MOSAIC_*` setting, with an example of each environment's settings (`docker/`).
- Registering with an invitation (UC-01): `POST /api/auth/invitations/check` says whether an invitation
  code can be used, and `POST /api/auth/register` registers through Heimdall, creates the account and
  signs the device in with its public keys, answering with a device session.
- Signing in with a password (UC-02): `POST /api/auth/login` signs a User of Mosaic's scope in through Heimdall,
  creates the account on the identity's first sign-in and signs the device in with its public keys, answering with
  a device session and whether the account has a vault, or with a two-factor challenge;
  `POST /api/auth/2fa/verify` completes the challenge with a code or a recovery code, and
  `POST /api/auth/2fa/challenge/resend` asks for a new email code. Wrong credentials, a locked identity and an
  identity of another scope are all answered 401 alike; sign-ins are limited per email address and per address.
- Signing in with Google (UC-03): `POST /api/auth/google` relays the app's Google ID token and its nonce to
  Heimdall in Mosaic's scope, with the invitation code on a Google account's first sign-in, creates the account the
  first time and signs the device in, answering with a device session and whether the account has a vault. A token
  Heimdall does not accept is 401, a new Google account without a valid invitation 403 (invite-only), an address
  that already has a password identity 409, and one Google has not verified 403; Google sign-in turned off for the
  scope is 503. Google sign-ins are limited per Google account and per address.
- Resetting a forgotten password (UC-04): `POST /api/auth/password-recovery` asks Heimdall to email a link to the
  web version's reset page and answers the same whether or not the address has an account, and
  `POST /api/auth/password-reset` sets the new password with the link's token, answering that the vault passphrase
  did not change. A link Heimdall no longer accepts (unknown, used or expired) is 400 "This link no longer works", a
  new password below Heimdall's rules names the field, and Heimdall unavailable is 503. Requests are limited per
  email address and per address.
- Renewing a device session (UC-05): `POST /api/sessions/renew` exchanges a renewal token for a new access token
  and a new renewal token, and records the device as active. Renewal tokens are single-use: an unknown token is
  401, and an already used one, an expired one, or a second renewal racing the first with the same token is 401
  and ends the session. Until Heimdall offers an identity-status endpoint for applications, renewal does not
  re-check the identity with Heimdall (README). Renewals are rate-limited with budgets of their own, apart from
  the sign-ins': per address (`MOSAIC_RATE_LIMIT_RENEWAL_PERMIT_LIMIT` / `_WINDOW_SECONDS`, 120 a minute) and per
  device session (`MOSAIC_RATE_LIMIT_SESSION_PERMIT_LIMIT` / `_WINDOW_SECONDS`, 10 a minute), each answering 429
  with `Retry-After` and keeping the session.
- Every protected request and hub connection now refuses, with 401, an access token whose device session has
  ended or whose device is gone, not only a missing or expired one.
- Signing out (UC-06): `DELETE /api/sessions/current` ends the calling device's session, a full or an agent
  device alike, so its access token and its renewal token stop working at once; a device that has already signed
  out gets 401. A renewal that read the session before it ended can no longer bring it back. Google sign-out is not
  relayed to Heimdall yet: Heimdall's endpoint needs the person token Mosaic does not keep past sign-in, and
  revokes nothing under its stateless tokens (README).
- Viewing the account (UC-07): `GET /api/accounts/me` answers the calling device with its account's name and email,
  creation date, plan and stored bytes against its quota. Only the account's own full devices read it: an agent
  device gets 403, and the answer is never cached. A server without payments has no plan section and takes its quota
  from the new optional setting `MOSAIC_QUOTA_ACCOUNT_BYTES` (unset is no limit); with payments, every account has no
  plan until subscriptions arrive. Stored bytes stay 0 until sync stores items.
- Every sign-in now copies the identity's name and email from Heimdall to the Mosaic account, reading the identity's
  own record with the token the sign-in returned (`GET /api/persons/{id}`, or `GET /api/scopes/{scopeId}/google-users/{id}`
  for a Google User). A read that fails keeps the copy the account had and does not fail the sign-in. The migration
  `AddAccountNameAndEmail` adds the two columns, empty for existing accounts until they next sign in. Neither is ever
  logged.
- Closing the account (UC-08): `DELETE /api/accounts/me` closes the calling device's account after a fresh
  re-authentication through Heimdall, sent in the body: the password (`{ password }`, signed in under the email the
  account keeps), then the two-factor challenge it may be answered with (`{ challengeToken, code | recoveryCode }`,
  to the same endpoint), or a new Google ID token (`{ idToken, nonce }`). The identity Heimdall signs in must be the
  account's own. An identity whose processing is restricted can close its account too: Heimdall answers it with a
  subject-rights-only token, which the closure accepts under that token's own audience (the configured one plus
  `.subject-rights`) and nowhere else; signing in with it is still 503. The server then cancels the account's subscription (nothing to cancel until billing), deletes every
  record of the account in one operation (its row cascades to its devices and their sessions, and to every table
  that belongs to an account), and tells its devices' live connections `DeviceSignedOut` (`{ reason: "AccountClosed" }`)
  before closing them; its other devices get 401 on their next request. The Heimdall identity stays. A failed
  re-authentication is 403 (never 401), an agent device 403, an account without a copied email 409, too many attempts
  429 (counted per account), and Heimdall or the subscription's cancellation unavailable 503: in each case nothing is
  deleted.
- Creating the vault's keys (UC-09): `POST /api/vault` stores the calling device's account's passphrase and recovery
  envelopes (`{ wrappedKey, salt, opsLimit, memLimit }`) and its first content keys (`{ id, kind, wrappedKey }`), every
  key wrapped on the device, and answers 201. The server checks only their shape and bounds (a wrapped key up to 1024
  bytes, a salt of 8 to 64 bytes, Argon2id limits from libsodium's minimums, 1 to 1000 content keys with distinct
  UUIDs, each of kind `Personal` or `Project` and exactly one `Personal`), stores them in one transaction, and never
  logs them. A second vault for the same account is 409, two
  devices racing included: the envelopes' one-of-each-kind-per-account index lets one of them win and stores nothing
  of the others. An agent device is 403, a key that is not one Mosaic makes 400, a body over 256 KiB 413. The keys do
  not count against the account's quota. The migration `AddVaultKeys` adds the `vault_envelope` and `content_key`
  tables, which cascade from the account, so closing it deletes them.
- The sign-in answers' `hasVault` (registration, password, two-factor and Google) is now true once the account's
  envelopes exist, so a device goes on to unlock the vault rather than create one.
- Unlocking the vault on a device (UC-10): `GET /api/vault` answers the calling device's account's passphrase and
  recovery envelopes (`{ passphraseEnvelope, recoveryEnvelope }`, each `{ wrappedKey, salt, opsLimit, memLimit }`)
  exactly as the vault's creation stored them, and `GET /api/keys` its current content keys (`{ contentKeys }`, each
  `{ id, kind, wrappedKey }`, sorted by identifier), still wrapped: the device opens them with the passphrase itself,
  and keeps the one of kind `Personal` as its personal key. An account without a vault is 404 on `GET /api/vault` and
  has no keys. An agent device is 403 on the envelopes and receives no key wrapped by the vault key. Neither answer is
  logged or cached.
- A content key's kind (UC-10): `Personal` for the vault's one personal key, `Project` for a project's. A vault's
  creation without exactly one personal key is 400, and a unique filtered index keeps an account to one personal key
  that is not retired, writers racing included. The migration `AddContentKeyKind` adds the `kind` column and marks the
  keys stored before it: an account's only current key is `Personal`, and an account with several (which no client
  made) has none marked, so a joining device says it cannot tell its personal key rather than guess.
- Pairing a device (UC-11): an unlocked full device opens a pairing with `POST /api/pairings`
  (`{ deviceKind: "Full" }`, or `{ deviceKind: "Agent", contentKeyIds }` with at least one of the vault's project
  keys), answered 201 once with the QR code's `pairingId` and one-time `secret` and an 8-character `code` of 31
  characters without look-alikes; the server keeps only their SHA-256. The new device, which has no session yet,
  asks with `PUT /api/pairings/request` (`{ code }` or `{ pairingId, secret }`, and its name, platform, client and
  public keys), receiving a one-time claim token; the device that opened it is told `PairingRequested` on the sync
  hub, reads the request with `GET /api/pairings/{id}` and answers with `PUT /api/pairings/{id}/approval`
  (`{ approved: true, sealedKeys }`, the vault key or each project's content key sealed to the new device, or
  `{ approved: false }`). The new device polls `POST /api/pairings/claim` (`{ pairingId, claimToken }`): 202 while
  the User decides, then 200 with its device session, its kind and its sealed keys; the server registers it as a
  full or agent device and keeps the keys sealed to it. A code or secret that names no pairing is 404 alike (it
  never says whether one exists), an expired or closed pairing 410, a second request 409, a decline 410 on the next
  claim. Only the full device that opened a pairing reads or answers it; agent devices are 403. A pairing works for
  `MOSAIC_PAIRING_LIFETIME_SECONDS` (default 600, 60 to 3600) and is used once.
- `GET /api/keys` also answers `sealedKeys`: the keys sealed to the calling device when it was paired, each
  `{ kind, contentKeyId, contentKeyKind, sealedKey }`; an agent device's are its projects' content keys.
- Rate limits for pairing: requests share the anonymous endpoints' per-address budget, and claims have their own
  per address (`MOSAIC_RATE_LIMIT_PAIRING_PERMIT_LIMIT` / `_WINDOW_SECONDS`, default 120 / 60) and per pairing
  (`MOSAIC_RATE_LIMIT_CLAIM_PERMIT_LIMIT` / `_WINDOW_SECONDS`, default 60 / 60).
- The migration `AddPairings` adds the `pairing`, `pairing_key` and `device_key_grant` tables, which cascade from
  the account (and from the device that opened a pairing or holds a grant), so closing the account deletes them.
- Changing the vault passphrase (UC-12): `PUT /api/vault/passphrase-envelope` replaces the calling device's account's
  passphrase envelope with `{ passphraseEnvelope, replacedWrappedKey }`: the new envelope (`{ wrappedKey, salt,
  opsLimit, memLimit }`, checked as a vault's creation checks it) and the wrapped key of the envelope the device read
  and opened with the current passphrase. It is replaced only while it still holds that key: an envelope replaced
  meanwhile, by another device changing the passphrase at the same moment included, is 409 and nothing changes, so the
  device asks for the passphrase now current. The recovery envelope, the content keys and the items are not touched.
  An agent device is 403, an account without a vault 404, a body that is not one Mosaic makes 400, over 16 KiB 413,
  and more than `MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT` changes per window of an account 429 with `Retry-After`. The
  migration `VaultEnvelopeConcurrency` makes the envelope's wrapped key its concurrency token; it changes no table.
- Managing devices (UC-14): `GET /api/devices` lists the account's devices whose session has not ended, the
  earliest signed in first, each with its name, platform, client, kind, an agent device's projects (the identifiers
  of the content keys sealed to it), sign-in date, last activity, its public keys and whether it is the calling
  device, with the keys removed devices held that are due to be replaced (`keyReplacement`). An agent device lists
  them too, but sees only its own projects and no key replacement. `DELETE /api/devices/{id}` removes another device
  of the account: its session ends, so its tokens stop working at once, the keys sealed to it are revoked, it is told
  `DeviceSignedOut` (`reason: DeviceRemoved`) on its live connections, which close, and the keys it held are recorded
  as due: the vault key for a full device, its projects' content keys for an agent device. Replacing them comes with
  UC-59. Removing a device already removed answers 200 again; the calling device itself is 409 (it signs out
  instead), another account's device or none 404 alike, an agent device 403, and more than
  `MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT` removals per window of an account 429 with `Retry-After`. A renewal racing
  the removal cannot bring the session back.
- A device's last activity is also recorded when it connects to the sync hub, at most once every five minutes.
- The migration `AddPendingKeyReplacements` adds the `pending_key_replacement` table, which cascades from the
  account and from the content key.
- Syncing changes (UC-15): `PUT /api/items/{id}` stores an item's revision, its encrypted content as the raw body and
  its content key, its Ed25519 signature, its base revision and when it was put in the Trash in `Mosaic-*` headers,
  as the item's only revision, numbered from the account's own sequence; the content it replaces is deleted. A base
  that is not the current revision is 409 with `currentRevision`, an item past `MOSAIC_QUOTA_ITEM_BYTES` or an
  upload past `MOSAIC_QUOTA_ACCOUNT_BYTES` 413 with the sizes and limits, an unknown content key 400, and an agent
  device uploading outside its projects, or putting an item in the Trash or taking it out, 403. A hosted
  deployment with payments on refuses every upload 402 until billing exists (M-09): no account has a subscription
  yet, so nothing syncs through it; a server with payments off syncs. `GET /api/changes?since=&limit=` pages
  through the items changed since a revision, oldest first, each once at its current revision;
  `GET /api/items/{id}/content` serves an item's current revision with the device that signed it. An agent device
  sees only its projects' items.
  Every other full device of the account, and the agent devices holding the item's key, are told `ItemsChanged`
  with the item's identifier and revision on the sync hub. The CORS policy exposes the `Mosaic-*` headers.
- `GET /api/devices` also answers `removedSigners`, to every device: each device whose session ended and that signed
  an item's current revision, with its kind, its signing key and `removedAtRevision`, the last revision number its
  signature is accepted for (UC-15 AF-08). Removing a device records that number, the account's last one, in the
  removal's transaction; for a session that ended otherwise it is the last current revision the device signed. The
  device list itself still holds only devices whose session has not ended.
- The migration `RecordDeviceRemovalRevision` adds the nullable `removed_at_revision` column to `device`.
- Closing an account now also erases the contents its devices uploaded from the storage volume.
- The setting `MOSAIC_QUOTA_ITEM_BYTES` is read: the item limit on a server without payments.
- The migration `AddItemsAndRevisions` adds the `item` and `revision` tables, which cascade from the account; the
  account's next revision number becomes a concurrency token, so an account's uploads are numbered and saved in
  order.
- The settings `MOSAIC_HEIMDALL_JWKS_URL`, `MOSAIC_HEIMDALL_TOKEN_ISSUER` and
  `MOSAIC_HEIMDALL_TOKEN_AUDIENCE` (required) and `MOSAIC_HEIMDALL_CALLER_KEY` (optional).
- `GET /api/accounts/me` also answers the account's item limit, `storage.itemBytes`: the largest item, encrypted, it
  may upload, so the app and the CLI refuse a file too large before copying it into the vault (UC-23 AF-01). The
  item limit and the quota now come from the same upload allowance the upload endpoint holds the account to: on a
  server without payments `MOSAIC_QUOTA_ITEM_BYTES` and `MOSAIC_QUOTA_ACCOUNT_BYTES` (`null` when unset); with
  payments both stay `null` until billing gives accounts a plan (M-09).
- Deleting permanently (UC-52): `DELETE /api/items/{id}` deletes an item in the Trash for good. Its encrypted
  content leaves the storage volume, its revision the database and its size the account's stored total; the item
  stays as a tombstone at the next revision number of the account, which `GET /api/changes` lists with `deletedAt`
  (and no size or trash time), so a device offline meanwhile learns of it, and the account's other full devices, and
  the agent devices holding its key, are told `ItemsChanged` with that number. 200 with `{ id, revision }`; 403 for
  an agent device; 404 for an item the vault does not have, another account's or one deleted already; 409 with
  `currentRevision` for an item not in the Trash, so a restoring that reached the server first wins; 503 with nothing
  changed when the content or the database cannot be written. A deleted item's content is 404, and an upload over it,
  whatever its base, is 410. The daily purge (UC-53) will delete through the same code. A new metric,
  `mosaic.sync.deletions`, counts deletions by who asked and outcome, and `mosaic.sync.uploads` counts uploads refused
  as `deleted`.
- The migration `PermanentDeletion` adds the nullable `deleted_at` column to `item`.
- Purging expired Trash items (UC-53): the daily `trash-purge` job, at 03:00 UTC, deletes every item of every account
  put in the Trash more than `MOSAIC_TRASH_RETENTION_DAYS` (30) days before it runs, exactly as a permanent deletion
  does (UC-52): content, revision and stored bytes go, a tombstone stays in `GET /api/changes`, and every device of
  the account is told `ItemsChanged`. An item restored before the job reaches it stays (AF-01). The items are walked
  100 at a time, each deleted on its own; a content the volume cannot erase leaves its item as it was, to be purged
  on the next run (AF-02), and does not stop the others. Running twice, or on two instances at once, deletes each
  item once. Each run logs one line of counts, without any identifier, and `mosaic.sync.deletions` counts its
  deletions with `by=purge` (`outcome=deleted`, or `unavailable` for a failure). `MOSAIC_TRASH_RETENTION_DAYS` is
  read now: 1 to 3650 days. A `Mosaic-Trashed-At` written with an offset other than UTC is stored as its instant;
  it was refused 503.
- The migration `IndexItemsInTheTrash` adds `ix_item_in_trash`, a partial index of `item`'s keys where `trashed_at`
  is set, so the purge reads only the items in the Trash.
- Creating a project's content key (UC-28): `PUT /api/keys/{id}` stores a new project's content key, made on a full
  device under its own UUID and wrapped there by the vault key, given as `{ kind, wrappedKey }` with the kind
  `Project`. The account's full devices read it with `GET /api/keys`, and items encrypted with it upload. 201 when it
  is stored; 200 when the same key was stored already, so a try whose answer was lost can be sent again; 400 for a key
  that is not one Mosaic makes, or the kind `Personal`, which comes only with the vault; 403 for an agent device,
  which cannot create projects; 404 without a vault; 409 when the account holds another key under that identifier,
  which stays; 503 when it cannot be stored now. Nothing of the key is logged.
- Subscribing to a calendar on the web (UC-43): `POST /api/calendar-feed` with `{ address }` is the web version's
  pass-through to a calendar's private address (FR-CA-11), answering the feed as `text/calendar` and keeping nothing
  of it; neither the address nor the feed is logged. Only full devices may use it (403 for an agent device, 401
  without a token). It fetches only absolute `http` or `https` addresses (400 `address-invalid`), only from the public
  internet, every hop's address checked and connected to as checked, so DNS rebinding cannot reach a private network
  (422 `address-not-public`), following at most 3 redirects (502 `too-many-redirects`), within
  `MOSAIC_CALENDAR_FEED_MAX_BYTES` (10 MiB, 502 `too-large`) and `MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS` (20, 504
  `too-slow`); a calendar server that cannot be reached or answers an error is 502 `unreachable` or `error-status`.
  Each account may fetch 60 times an hour (`MOSAIC_RATE_LIMIT_CALENDAR_FEED_*`), then 429 with `Retry-After`. A new
  metric, `mosaic.calendar.feeds`, counts fetches by outcome. `MOSAIC_CALENDAR_FEED_TEST_HOSTS`, for the end-to-end
  tests alone, names hosts reached without the network check, and is refused outside the `E2E` environment.
- Moving the vault to another remote (UC-55): `PUT /api/vault/move` records, from a full device, where the account's
  vault went (`{ kind, address }`: `Server` with its http or https address, or `Device`, `Folder`, `Dropbox` or
  `OneDrive`), when and by which device, and tells the account's devices `VaultMoved` on the sync hub. The same move
  again answers 200 with the record that stands; another one is 409 with it; an agent device is 403, an account
  without a vault 404, and an invalid target 400. It is accepted whatever the subscription. `GET /api/vault/move`
  answers the move to every device of the account, or 404. Once the vault is moved, `GET /api/changes`, uploads,
  permanent deletions, new content keys, a passphrase change and opening a pairing answer 410 with `data.moved`,
  while the items, the envelopes and the content keys stay readable. Nothing of the vault is deleted. A server that
  takes in vaults moved by another server's web version lists that web version's origin in `MOSAIC_CORS_ORIGINS`.
- `POST /api/vault` takes `formerDevices`, the devices of the remote a vault is moved from, each with its identifier,
  kind, name (or none) and signing key, at most 1000 and stored with the vault; an identifier of one of the account's
  own devices is 400. `GET /api/devices` answers them to every device as `formerDevices`, so the devices still check
  the history entries and comments they signed.
- The migration `AddVaultMoves` adds the `vault_move` table (one per account) and the `former_device` table, both
  cascading from the account.
- Replacing the keys after removing a device (UC-59). `PUT /api/keys/replacement-claim` claims the replacement
  for a full device, or renews its claim, for two minutes (409 with the holder when another device holds it), and
  `DELETE` releases it; `GET /api/devices` answers the claim in `keyReplacement.claim`. `PUT /api/vault/envelopes`
  replaces the vault key after a full device was removed, in one transaction: both envelopes, every content key
  wrapped again, a successor for each key due (`replaces`), the new vault key sealed to every remaining full device
  and each successor to the agent devices that held the key it replaces. It names the vault key version it replaces:
  of two replacements one is stored, the other is 409; the same one sent again is 200. A key made or a device signed
  in meanwhile is 409, a seal to a removed or unknown device 400. `PUT /api/keys/{id}` with `replaces` stores the
  successor of a key a removed agent device held, and `PUT /api/devices/{id}/keys` seals keys to one remaining device
  (404 for a removed, ended, former or other account's device). `DELETE /api/keys/{id}` retires a replaced key once no
  item kept, in the Trash included, is encrypted with it (409 while one is): its wrapped bytes are erased, the keys
  sealed of it deleted, and it is no longer due. Each step needs the caller's claim (409 without it); agent devices
  are 403, and the vault's devices are told `KeysChanged` on the sync hub with the new version.
- Changing an agent device's projects (UC-60). `PUT /api/devices/{id}/keys` also gives an agent device a project,
  the project's current key sealed to it alone, without the replacement's claim (400 for a key that is not a
  project's current one or a full device named, 403 from an agent device, 404 for an unknown or removed device, 409
  while another device holds the claim, 503 when it fails partway). `DELETE /api/devices/{id}/keys/{keyId}` takes a
  project away (`{ deviceId, keyId, removed, keyReplacement }`): the key sealed to the device goes, with those of the
  keys it replaced, and the key is due, replaced at once by the full device; the server then sends the agent none of
  its items and refuses its uploads to it (403). Its last project is 409 (remove the device instead), a key replaced
  meanwhile 409, a project already taken `removed: false`. Both take the claim only for that moment and release it in
  every case, failure included; the vault's devices are told `KeysChanged`.
- `GET /api/keys` and `GET /api/vault` answer `vaultKeyVersion`, and each content key and sealed key the key it
  `replaces`. `PUT /api/keys/{id}` takes `vaultKeyVersion`, and refuses a key wrapped by a vault key replaced since
  (409); while another device holds the replacement's claim, a new project key is 409.
- Reading the plans (UC-71): `GET /api/server`, anonymous and cacheable for five minutes, says whether the server
  takes payments (`paymentsEnabled`) and, when it does, the plans `Sync`, `SyncPlus` and `SyncPro` with their storage
  and item size in bytes and their monthly and yearly prices as Moneta's catalogue lists them, each in every currency
  it is sold in (`prices: [{ period, amounts: [{ currency, amount }] }]`, read at most once an hour, the last prices
  kept while Moneta cannot be read, none before the first read); without payments, no plans and the server's `limits`
  from `MOSAIC_QUOTA_ACCOUNT_BYTES` and `MOSAIC_QUOTA_ITEM_BYTES` (`null` for no limit). The sizes are one catalog in
  the server's code; Moneta's price identifiers are never shown.
- Payments through Moneta, reached only through `ArturRios.Billing` and `ArturRios.Billing.Moneta`, by card only. With
  `MOSAIC_PAYMENTS_ENABLED`, the server needs `MOSAIC_MONETA_BASE_URL`, `MOSAIC_MONETA_API_KEY`,
  `MOSAIC_MONETA_WEBHOOK_SECRET`, `MOSAIC_MONETA_PRICE_IDS`, `MOSAIC_MONETA_SUCCESS_URL` and
  `MOSAIC_MONETA_CANCEL_URL`, and takes `MOSAIC_MONETA_RETURN_URL`; `/internal/health` checks Moneta as `billing`.
- Applying Moneta's events (UC-75): with payments on, `POST /api/billing/events` takes an event whose Standard
  Webhooks signature verifies, records it once and applies it to the account its checkout's reference names, proved
  under the webhook secret: a subscription's state, plan, period and period end follow Moneta's, from the price's
  entry in `MOSAIC_MONETA_PRICE_IDS`. `Active` makes it active, `PastDue` past due (uploads go on), `Suspended`
  unpaid (uploads refused with a message of their own, no deletion date), a cancellation at the period's end
  `Cancelled` (uploads go on until Moneta ends it), and `Canceled` ends it. An event that matches no account is
  answered `200` and not recorded; unknown prices, repeats and older events are recorded and change nothing. Every
  device of the account is told `SubscriptionChanged`. `MOSAIC_RATE_LIMIT_BILLING_EVENTS_*` (120 a minute per
  address) limits the endpoint, and `mosaic.billing.events` counts the events by outcome.
- `GET /api/subscription` answers the account's subscription (`source` `Paid` or `Grant`; `status` `Active`,
  `PastDue`, `Unpaid`, `Cancelled` or `Ended`), scheduled change, vault deletion date and limits to a full device.
- `MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS` (default 30, 1 to 3650) sets how long an ended subscription's vault is
  kept.
- The migration `AddSubscriptions` adds the `subscription` table.
- Subscribing to a plan (UC-72): `POST /api/subscription/checkout` with `{ plan, period }` creates Moneta's hosted
  checkout for the plan's price, with only the account's public identifier as its reference, and answers its
  `checkoutId` and `checkoutUrl`; `404` with payments off, `403` from an agent device, `400` for a plan or period the
  server does not sell, `409` while a subscription or grant is live or the subscription is unpaid, `503` when Moneta
  cannot be reached or refuses, and `429` past the account's `MOSAIC_RATE_LIMIT_CHECKOUT_*` budget (20 an hour).
  `mosaic.billing.checkouts` counts them by outcome.
- A second paid subscription for an account whose subscription is live is not applied: it logs a warning without
  identifiers and counts `duplicate-subscription`, so the Owner can cancel and refund it in Moneta.
- `MOSAIC_MONETA_TEST_API_URL`, for the end-to-end tests only: the fake Moneta the server calls instead, honoured only
  in the `E2E` environment; in any other it is ignored, with a warning at start-up.
- Changing the plan (UC-73): `POST /api/subscription/change/preview` and `POST /api/subscription/change` with
  `{ plan, period }`. Every change is asked of Moneta at once: one that makes nothing smaller applies at once, Moneta
  charging the difference, and its event applies it; one that makes anything smaller Moneta schedules for the
  renewal, and the server keeps a record of it for the devices. The preview answers when the change applies and the
  new plan's catalogue price. A downgrade the data does not fit is refused `409` with how much to delete; Moneta
  refusing a change is `409` `change-refused`, and Moneta unreachable `503` `billing-unavailable`.
  `DELETE /api/subscription/change` keeps the plan, asking Moneta for the current one again. Every change and keeping
  of the plan spends the account's `MOSAIC_RATE_LIMIT_PLAN_CHANGE_*` budget (30 an hour), previews none;
  `mosaic.billing.plan_changes` counts them by operation and outcome.
- `MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS` (default 7, 1 to 60): from then before the renewal, a scheduled
  downgrade the data outgrew shows `scheduledChange.excessBytes`, and the daily `downgrade-warning` job tells the
  devices `SubscriptionChanged`.
- The migration `AddScheduledChanges` adds when a scheduled change applies.
- Managing billing (UC-74): `POST /api/subscription/portal` creates a session link into Moneta's customer area for the
  account's paid subscription, sending Moneta its customer identifier alone, and answers it as `url`. The link is
  never logged or stored. Refused without a paid subscription to manage (`409`), from an agent device (`403`) and
  with payments off (`404`); allowed for an unpaid subscription, so it can be paid. Each session spends the account's
  `MOSAIC_RATE_LIMIT_PORTAL_*` budget (20 an hour), and `mosaic.billing.portal_sessions` counts them by outcome.
- The migration `MoveBillingToMoneta` replaces the former provider's notifications table with `billing_event`,
  names the subscription's identifiers at the provider provider-neutrally (`provider_subscription_id`,
  `provider_customer_id`), marks paid subscriptions `Paid`, and drops the columns of the first payment, the payment
  method and the scheduled change's notice.
- Ending a subscription (UC-76): a paid subscription ends when Moneta's event says so, and a grant past its end date
  shows `Ended` and refuses uploads from that instant; the daily `subscription-end` job marks grants ended and sets the
  vault deletion date, the date `GET /api/subscription` already showed, and ends a paid subscription cancelled, past
  due or unpaid whose event has not arrived a day after its period's end, once Moneta answers that it ended it: a
  cancelled one at its period's end, a past-due or unpaid one at the run, so its vault gets the full retention
  (FR-BL-16); a renewal saved at the same moment wins. An active paid subscription is never read back. After the
  retention the daily `ended-vault-deletion` job
  deletes the account's items, content keys, envelopes, sealed keys, pairings and stored contents, keeping the
  account, its devices and its revision counter, unless a subscription saved one instant earlier accepts uploads.
  Both jobs log counts only.
- After the deletion, `GET /api/vault`, `GET /api/keys` and `GET /api/changes` answer `410` with
  `vaultDeletedAt`, and `GET /api/subscription` shows `vaultDeletedAt`. `POST /api/vault` uploads the vault again
  from a device that holds it, once a subscription accepts uploads (`402` before), keeping the `vaultKeyVersion` the
  device sends.
- The migration `VaultDeletedAt` adds when the server deleted an account's vault.
- Granting a plan (UC-77): the server's owner signs a device in as the owner with `owner: true` on
  `POST /api/auth/login` and `POST /api/auth/2fa/verify`, relayed to Heimdall without a scope and accepted only for a
  Scope Admin owning Mosaic's scope, and asks for a password reset with `owner: true` on
  `POST /api/auth/password-recovery`. `POST /api/admin/grants`
  grants the account an email names a plan until a date or with no end, replacing a grant or a paid subscription that
  ended, clearing the vault deletion date and telling its devices; `POST /api/admin/grants/removal` ends a grant now,
  as any subscription ends. Each request re-authenticates the owner with Heimdall under the calling account's email
  (`403` `not-owner` for anyone else), within the account's `admin-sign-in` budget. A paid subscription that accepts
  uploads is refused `409` until cancelled, an email no account keeps is `404`, and a removal without a grant `409`.
  The log never names the account; `mosaic.billing.grants` counts grants and removals by outcome.
  `GET /api/accounts/me` says `plan.granted: true` for a grant, whose `renewsAt` is when it ends, or null for none.

### Changed

- The server's owner's password recovery (`owner: true` on `POST /api/auth/password-recovery`) now names Mosaic's
  scope with `scopeAdmin: true` (Heimdall FR-PR-09) instead of no scope, so Heimdall's email comes from Mosaic's
  sender and links to the web version's reset page, as a User's does, and the answer is a User's. It needs a Heimdall
  that knows `scopeAdmin`.
- With payments on, uploads are accepted while the account's subscription is active, past due, or cancelled until
  Moneta ends it, within its plan's storage and item limits (FR-BL-02), instead of never;
  `GET /api/accounts/me` names the plan and when it renews.
- Closing an account with a live paid subscription now cancels it in Moneta at once first.
- An event of another paid subscription of the account no longer takes the place of a live grant.
- Removing a full device now records each content key the vault keeps as due with the vault key, and
  `keyReplacement.contentKeyIds` lists the keys due without a successor in every case; `retiringKeyIds` lists those
  with one that are not retired yet. Uploads, and opening an agent device's pairing, refuse a replaced key as unknown.
- The migration `ReplaceKeys` adds the key's successor (`replaces_id`, `replaced_at`), the envelopes'
  `vault_key_version` and the `key_replacement_claim` table, keeps one personal key that is not replaced, and records
  each key of a vault whose full device was removed earlier as due with its vault key.
