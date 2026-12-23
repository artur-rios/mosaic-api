# Backup and restore

The hosted service keeps two things that cannot be rebuilt: the PostgreSQL database and the storage volume of
encrypted contents (`MOSAIC_STORAGE_PATH`). Both are backed up daily (IR-20 of the Operations & Infrastructure
Document). The same procedure serves a self-hoster, with the names of `deploy/self-host/`.

Everything stored is either metadata or ciphertext: a backup holds no passphrase, unwrapped key or plaintext, and
cannot be read without the accounts' keys. It still holds account metadata, so it is kept as private as the server.

> **Owner's task.** Test the restore once, end to end, before the first release, and record the date here. Until
> then this procedure is written but unproven.
>
> Restore last tested: 2026-12-23, data-level. The night's dumps of production and homologation (yggdrasil's
> backup: `postgres mosaic-api-<environment>-db-1` and `volume mosaic-api-<environment>_storage`) were restored
> into throwaway PostgreSQL 19 containers and volumes on the Application Server, with no network. Every table's
> row count, and every file's checksum and owner, matched the live ones (homologation: 1 account, 5 revisions,
> 5 files; production had no account yet). Step 4, starting the server and signing a device in, was not part of it.

## What belongs together

The database and the volume describe each other: the database records which revisions exist, the volume holds
their contents. Take both in the same window, the database first, and restore them as a pair. A volume newer than
its database holds files nothing refers to, which is harmless; a database newer than its volume refers to contents
that are missing, which devices report as failed downloads. Hence the order.

## Daily backup

1. **Database**, in PostgreSQL's custom format, from a host that reaches it, with the password in the environment
   or `~/.pgpass`, never on the command line:

   ```bash
   pg_dump --format=custom --no-owner --file="mosaic-$(date -u +%F).dump" \
     --host=<host> --username=<user> mosaic
   ```

   With the self-hosting Compose file:

   ```bash
   docker compose exec -T postgres pg_dump --format=custom --no-owner --username=mosaic mosaic \
     > "mosaic-$(date -u +%F).dump"
   ```

   Heimdall's database (`heimdall`) is backed up the same way, by Heimdall's own procedure on the hosted service,
   and by the same command with `heimdall` in place of the last `mosaic` for a self-hoster.

2. **Storage volume**, after the dump, as an archive of the directory. Files are written atomically (a temporary
   file renamed into place), so a copy taken while the server runs holds whole files only. Leave out the
   temporary files that start with `.tmp-`:

   ```bash
   tar --create --gzip --exclude='.tmp-*' --file="storage-$(date -u +%F).tar.gz" \
     --directory=<MOSAIC_STORAGE_PATH> .
   ```

   With the Compose file, through a throwaway container that mounts the volume read-only:

   ```bash
   docker run --rm -v mosaic_mosaic-storage:/data/storage:ro -v "$PWD":/backup alpine \
     tar --create --gzip --exclude='.tmp-*' --file="/backup/storage-$(date -u +%F).tar.gz" \
     --directory=/data/storage .
   ```

3. **Off the machine.** Copy both files to storage outside the server's host, keep at least 30 daily copies, and
   check that each day's pair arrived and is not empty.

## Restore

1. **Stop the server**, so nothing writes while the pair is put back: `docker compose stop mosaic-api`, or stop
   the deployment's container.

2. **Database.** Restore into an empty database, then let the server bring it up to its own version:

   ```bash
   dropdb --host=<host> --username=<user> mosaic          # only when replacing a damaged one
   createdb --host=<host> --username=<user> mosaic
   pg_restore --no-owner --dbname=mosaic --host=<host> --username=<user> mosaic-<date>.dump
   ```

   With the Compose file:

   ```bash
   docker compose exec -T postgres dropdb --username=mosaic --if-exists mosaic
   docker compose exec -T postgres createdb --username=mosaic mosaic
   docker compose exec -T postgres pg_restore --no-owner --username=mosaic --dbname=mosaic < mosaic-<date>.dump
   ```

3. **Storage volume.** Empty the directory and unpack the archive of the same date into it:

   ```bash
   find <MOSAIC_STORAGE_PATH> -mindepth 1 -delete
   tar --extract --gzip --file=storage-<date>.tar.gz --directory=<MOSAIC_STORAGE_PATH>
   ```

   The directory must belong to the user the server runs as (the image's non-root user, `$APP_UID`).

4. **Start the server.** The entrypoint applies any migration newer than the backup (`--migrate`), then the
   server starts. Check it:

   - `GET /healthcheck` answers `200` with `database` and `storage` both `Healthy`;
   - `/internal/health` on the metrics port shows Heimdall `Healthy`;
   - a device signs in and downloads an item stored before the backup.

## Testing the restore

Restore the latest pair into a scratch environment (the self-hosting Compose file with its own `.env` does), never
over the live one, and go through step 4. Record the date above and the time the restore took.
