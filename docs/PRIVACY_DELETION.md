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

Email proof uses the existing fresh-token validation (10 minutes) and must match an active identity on this member. Phone proof uses the existing phone verification provider and the same account-binding check. A member header alone cannot authorize deletion. Tokens are never stored in privacy tasks, manifests, alerts or outbox payloads. The existing command-replay component stores a hash and the accepted response for 24 hours; deletion preserves that minimal receipt for authorized replay with the same key/body. Deactivation immediately invalidates the member session. A 401 alone cannot confirm deletion.

## Lost responses

Before sending the POST, updated mobile clients save a private receipt on the device and supply 32 random bytes in base64 as `X-Deletion-Receipt`. The command transaction records the digest and a digest of the original request key in a separate 24-hour replay entry. It contains no member identifier or identity proof. Older clients can omit the receipt header.

The device checks `GET /v1/auth/deletion-receipt` with `Authorization: DeletionReceipt <secret>` and the original `Idempotency-Key`. Only 204 confirms acceptance. A missing, expired or mismatched receipt returns 404 without revealing account data. Keep both headers out of logs. A successful check confirms that deactivation started. The worker ledger tracks final erasure separately.

The app checks after an uncertain response, before resubmission, when returning to the foreground, on session rejection and at startup for the same member. Recovery never automatically sends a DELETE request. A manual retry with the same proof reuses the original key. Requests submitted to an older Core version cannot acquire receipts retrospectively.

New requests start in `PROCESSING`. Fresh member confirmation reuses and starts an existing `OPEN`/`VERIFIED` request. The worker automatically picks up existing `PROCESSING`/`VERIFIED` requests. Legacy `OPEN` requests can also be identity-verified by an administrator; that verification now starts processing immediately. Rejection remains possible before processing. Irreversible processing cannot be rejected or moved backwards.

## Cleanup and failures

One fixed worker uses the existing nine-domain task ledger. Each database domain and its completion evidence commit together. Completed domains are skipped on retry. Existing valid V1/external evidence is honored for non-IAM domains; IAM now requires Entra deletion evidence (V3). Blob IO runs outside database transactions; short preparation stores the file/resource references needed after source records disappear. Session advisory locks serialize replicas and image/NLP writers. A stopped worker releases its locks, and the next poll resumes unfinished work.

The worker removes files, identities, sessions/devices/tokens, profile/questionnaire content, imported contact data and vectors. It redacts authored messages and intent text, closes chats, disconnects relationships, and minimizes replay/audit copies. Opaque member/request IDs, evidence and shared FK tombstones remain; peers' authored messages and shared event records remain. Azure soft-deleted objects, backups and recovery copies follow infrastructure retention policies. Completion does not mean physical backup destruction.

Failures preserve other domains' progress and retry after five minutes. After three failures, an overdue/one-day-old request, or an attribution/schema/permission blocker, the request appears in the admin **Needs attention** queue. One durable `PrivacyDeletionAttentionRequired.v1` outbox event records the episode; repeated failures emit controlled error logs. Completion emits `PrivacyRequestCompleted.v1` once. The portal refreshes automatically and expands task details only when needed. Production Azure Monitor sends attention and missing-poll alerts through the existing operational action group.

Analytics cleanup uses only this member's registered pseudonym aliases and verified legacy coverage. New attributed events require a registered alias; inactive members cannot ingest new attributed events. Existing legacy members may require a one-time mapping/absence check by the analytics owner. A missing legacy mapping blocks only that member's analytics task, while other cleanup proceeds. It never treats another member's events as a global blocker or claims unknown historical data was erased.

## Coordinated release

The SQL belongs in the database repository: [migration 023](../../database/olga-database/migrations/023_resumable_privacy_deletion.sql). Apply it after 022, before the matching Core/NLP code and mobile/admin clients. The database generator and checked-in full setup include the same body. No SQL remains owned by Core for this workflow.

Deploy the Core API/worker and NLP guard, then the mobile/admin changes; coordinate the client release because older mobile deletion calls do not provide fresh ownership proof. The Entra extension below adds worker credential settings and a production operational alert. Existing unrelated infrastructure edits are preserved. The worker uses the existing blob endpoint/container/identity configuration; additional private containers can be allowlisted with `PrivacyDeletion:AdditionalContainers`.

No applications, builds, tests, SQL, plans or deployments were run locally. Required CI checks (run from each repository) are:

| Repository | CI command (PowerShell) |
| --- | --- |
| Database | `psql $env:OLGA_TEST_POSTGRES -v ON_ERROR_STOP=1 -f migrations/023_resumable_privacy_deletion.sql` |
| Core | `dotnet test tests/Olga.Core.Tests/Olga.Core.Tests.csproj` |
| Admin portal | `npm run typecheck` |
| Mobile | `npx --no-install tsc --noEmit` |
| NLP | `dotnet test` |

The one Core repository integration scenario requires `OLGA_TEST_POSTGRES` pointing to a disposable PostgreSQL 17 database with the full schema and migration 023. It covers partial cleanup, one durable alert, per-member analytics isolation, retry, duplicate workers and replay. Completed evidence fixtures remain in that disposable database because production triggers forbid reopening completed requests. Azure storage/version deletion and integration-event delivery still require deployment-environment verification with disposable data.

## Entra account deletion and timing

Apply migration 025 after 024 before deploying Core API/worker. Verified email signup, lookup, linking, contact updates
and deletion retain the signed Entra tid/oid in iam.member_entra_account, bound to the verified local email.
References survive contact changes and are removed only after Entra deletion succeeds. IAM deletes those exact Entra users
before removing local identities; 404 is a successful replay. No email search is used. Phone-only accounts need no
Entra deletion. This removes the OLGA External ID user, not their upstream Google/Apple account. Entra's standard
recovery retention still applies and is separate from OLGA's 30-day processing deadline.

Provision a dedicated application in the matching External ID tenant with Graph application permission
User.ReadWrite.All and admin consent, without directory administrator roles. Store its client secret in Key Vault
using the existing secure secret process. Set Terraform privacy_deletion_entra_client_id and
privacy_deletion_entra_secret_uri; the worker uses the existing external tenant ID. No secret goes into Terraform state.
Production infrastructure rejects missing or partial credential settings. This is one-time deployment setup; normal requests need no administrator clicks.

Existing five-minute task retries cover Entra errors and honor longer Graph Retry-After values (up to one day).
Mapping, configuration, authentication, permission and tenant errors immediately enter Needs attention. Other cleanup
continues, but local identities remain reserved until Entra deletion succeeds. IAM completion requires CORE_DELETE_V3.
Completed legacy requests are not reopened. In-progress legacy requests whose identity rows were already erased need
ownership reconciliation; unmapped email rows acquire their object IDs on verified login/deletion. Never guess an ID.

PrivacyDeletion:CleanupTargetMinutes defaults to 5; StuckAfterMinutes defaults to 15. The 30-day due_at is unchanged.
Polling flags aged requests independently of task failures, with one durable attention event. Production Azure Monitor
uses repeated attention logs and missing successful polls to notify the existing operational action group.
This target is configurable and is not a measured completion guarantee.

CI: dotnet test tests/Olga.Core.Tests/Olga.Core.Tests.csproj
Database: psql $env:OLGA_TEST_POSTGRES -v ON_ERROR_STOP=1 -f migrations/025_entra_account_deletion.sql
Verify Graph, Key Vault and alert delivery using disposable accounts in the deployment environment.
