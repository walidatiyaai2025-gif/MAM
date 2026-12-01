# MAM 0.12.19-p12.53 — Worker SQL lease timeout hotfix

## Production incident
On 2026-11-29, the production `MAM.Worker.exe` terminated with an unhandled `Microsoft.Data.SqlClient.SqlException` (error -2 / Execution Timeout Expired) while opening the transaction in `SqlServerMediaProcessingService.LeaseNextAsync`. The authoritative processing queue remained intact but no jobs were consumed until the Task Scheduler worker was started again.

## Changes
- Catch SQL Server errors at the **worker cycle** boundary, including failures to acquire processing leases and backup SQL operations.
- Persist bounded structured diagnostics (`worker-sql-cycle-failed`, SQL error number, correlation ID, worker identity and retry delay).
- Apply a bounded exponential backoff (2–60 seconds) and resume polling without mutating job or lease state.
- Retain fail-fast non-zero exit semantics for `--once` acceptance runs.
- Add repository acceptance assertions for the recovery contract.

## Deliberate boundaries
- No changes to SQL catalog, migrations, Primary or Backup original media, production secrets, DPAPI, or authentication.
- No automatic retry of individual media jobs marked `Failed`; existing retry eligibility limits continue to apply.
- A missing or invalid source file, non-timestamped speech and FFmpeg media errors still fail the affected job as designed, not the whole Worker.
- No code changes to the visual segment and image-search charter's protected implementation.
- The upstream cause of SQL blocking/timeout must still be investigated on the target SQL Server; this release prevents one SQL timeout from terminating the background loop but does not remove database contention.

## Production upgrade
Use the official Windows `DiwanMAM-Server-Setup-0.12.19-p12.53-x64.exe` over the existing installation, **do not uninstall first**. The setup's protected upgrade mode must verify its safety set and SQL backup before replacing binaries, preserve production configuration/DPAPI/Primary/Backup and restart API/Web/Worker. Verify the SHA-256 against `setup-manifest.json` before launch.

## Verification
- Repository source and .NET tests: required before merge.
- Build from the exact fetched `origin/main` after merge.
- Actual production upgrade/worker queue progression: site acceptance, not claimed by build success.
