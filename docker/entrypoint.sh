#!/bin/sh
set -e

# The server applies its own migrations: `--migrate` brings the database up to date and exits, before the server
# starts. Opt-out (MOSAIC_RUN_MIGRATIONS=false) rather than unconditional, so a deployment that applies migrations
# out of band (a separate step, or a second replica that must not race the first) can skip it without another image.
#
# The connection string reaches it through the environment (MOSAIC_DATA_CONNECTIONSTRING), never its command line: a
# process's arguments can be listed by any user on the host, its environment only by its owner.
if [ "${MOSAIC_RUN_MIGRATIONS:-true}" = "true" ]; then
    echo "entrypoint: applying the database migrations..."
    dotnet /app/ArturRios.Mosaic.WebApi.dll --migrate
fi

exec "$@"
