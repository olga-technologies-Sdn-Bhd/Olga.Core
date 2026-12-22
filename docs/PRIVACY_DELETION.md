# Automatic account deletion

The member confirms deletion, verifies a registered email/phone through the existing contact-verification UI, then signs out. Core immediately deactivates the account and starts cleanup. There are no administrator processing/completion clicks for ordinary requests.

`POST /v1/me/privacy-requests` requires `Idempotency-Key` and this body for deletion:

```json
{
  "request_type": "DELETE",
  "confirmed": true,
  "proof": { "provider": "EMAIL", "value": "member@example.com", "verification_token": "fresh-token" }
}
```

Email proof uses the existing fresh-token validation (10 minutes) and must match an active identity on this member. Phone proof uses the existing phone verification provider and the same account-binding check. A member header alone cannot authorize deletion. Tokens are never stored in privacy tasks, manifests, alerts or outbox payloads. The existing command-replay component stores a hash and the accepted response for 24 hours; deletion preserves that minimal receipt so a lost response can be retried safely with the same key/body.

New requests start in `PROCESSING`. Fresh member confirmation reuses and starts an existing `OPEN`/`VERIFIED` request. The worker automatically picks up existing `PROCESSING`/`VERIFIED` requests. Legacy `OPEN` requests can also be identity-verified by an administrator; that verification now starts processing immediately. Rejection remains possible before processing. Irreversible processing cannot be rejected or moved backwards.

## Cleanup and failures

One fixed worker uses the existing nine-domain task ledger. Each database domain and its `CORE_DELETE_V2` evidence commit together. Completed domains are skipped on retry. Existing valid V1/external evidence is honored. Blob IO runs outside database transactions; short preparation stores the file/resource references needed after source records disappear. Session advisory locks serialize replicas and image/NLP writers. A stopped worker releases its locks, and the next poll resumes unfinished work.

The worker removes files, identities, sessions/devices/tokens, profile/questionnaire content, imported contact data and vectors. It redacts authored messages and intent text, closes chats, disconnects relationships, and minimizes replay/audit copies. Opaque member/request IDs, evidence and shared FK tombstones remain; peers' authored messages and shared event records remain. Azure soft-deleted objects, backups and recovery copies follow infrastructure retention policies. Completion does not mean physical backup destruction.

Failures preserve other domains' progress and retry after five minutes. After three failures, an overdue/one-day-old request, or an attribution/schema/permission blocker, the request appears in the admin **Needs attention** queue. One durable `PrivacyDeletionAttentionRequired.v1` outbox event records the episode; repeated failures emit controlled error logs. Completion emits `PrivacyRequestCompleted.v1` once. The portal refreshes automatically and expands task details only when needed. There is no new email/operations notification service or infrastructure rule.

Analytics cleanup uses only this member's registered pseudonym aliases and verified legacy coverage. New attributed events require a registered alias; inactive members cannot ingest new attributed events. Existing legacy members may require a one-time mapping/absence check by the analytics owner. A missing legacy mapping blocks only that member's analytics task, while other cleanup proceeds. It never treats another member's events as a global blocker or claims unknown historical data was erased.

## Coordinated release

The SQL belongs in the database repository: [migration 023](../../database/olga-database/migrations/023_resumable_privacy_deletion.sql). Apply it after 022, before the matching Core/NLP code and mobile/admin clients. The database generator and checked-in full setup include the same body. No SQL remains owned by Core for this workflow.

Deploy the Core API/worker and NLP guard, then the mobile/admin changes; coordinate the client release because older mobile deletion calls do not provide fresh ownership proof. No infrastructure changes are required. Existing unrelated infrastructure edits are preserved. The worker uses the existing blob endpoint/container/identity configuration; additional private containers can be allowlisted with `PrivacyDeletion:AdditionalContainers`.

No applications, builds, tests, SQL, plans or deployments were run locally. Required CI checks (run from each repository) are:

| Repository | CI command (PowerShell) |
| --- | --- |
| Database | `psql $env:OLGA_TEST_POSTGRES -v ON_ERROR_STOP=1 -f migrations/023_resumable_privacy_deletion.sql` |
| Core | `dotnet test tests/Olga.Core.Tests/Olga.Core.Tests.csproj` |
| Admin portal | `npm run typecheck` |
| Mobile | `npx --no-install tsc --noEmit` |
| NLP | `dotnet test` |

The one Core repository integration scenario requires `OLGA_TEST_POSTGRES` pointing to a disposable PostgreSQL 17 database with the full schema and migration 023. It covers partial cleanup, one durable alert, per-member analytics isolation, retry, duplicate workers and replay. Completed evidence fixtures remain in that disposable database because production triggers forbid reopening completed requests. Azure storage/version deletion and integration-event delivery still require deployment-environment verification with disposable data.
