# Changelog

All notable changes to the Mosaic API are recorded in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- The server's foundation: the ASP.NET Core solution, its configuration with `--validate-configuration`
  and `--migrate`, device session tokens, the sync hub at `/hubs/sync`, the Heimdall and Paddle clients,
  the content storage volume, rate limits, the daily job scheduler, `/healthcheck`, `/api/about`, the
  private metrics port with `/metrics` and `/internal/health`, and Paddle's notification endpoint.
- The Docker image and the self-hosting Compose file (`deploy/self-host/`), with Heimdall and PostgreSQL.
- The backup and restore procedure (`docs/operations/backup-and-restore.md`).
