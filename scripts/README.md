# Administrative account deletion

`Remove-OlgaAccount.ps1` targets one OLGA External ID user per invocation in
`dev` or `prod`. Use an authorized administrative login with Azure CLI access to
the matching tenant, the API identity secret and PostgreSQL. It uses PowerShell
7.6 and cached Npgsql and Logging.Abstractions 10.0.4 packages. Preview first.

```powershell
$dbUser = az ad signed-in-user show --query userPrincipalName -o tsv
$target = @{ Environment = 'dev'; Email = 'member@example.com'; DatabaseUser = $dbUser }
./scripts/Remove-OlgaAccount.ps1 @target
```

After checking the preview, repeat with `-Execute -ExpectedObjectId <guid>`.
For a database member also pass `-ExpectedMemberId <member_id>`. If the legacy
member has no mapping, review the exact login and email match before adding
`-ReconcileUnmappedEmail`. Use only for authorized administrator deletions.

For Apple sign-in through Entra in either environment, use the email shown
in OLGA, including an Apple private relay address. The script checks the Apple
issuer and requires one existing mapping matching the member, email hash,
tenant and Entra object. An unmapped Apple login must be linked through
verified sign-in first. `-ReconcileUnmappedEmail` cannot override this check.

Other Entra-only accounts are deleted directly. Member deletions are queued for the
privacy worker. Check the returned request ID in the privacy queue for completion
of all nine domains, including storage. Anonymized records and provider retention
remain. Upstream Google and Apple accounts are unaffected.

# Dev account reset

`Delete-DevAccount.ps1` physically deletes a member, their dependent PostgreSQL rows,
and Azure Blob files. It defaults to a preview and accepts only the documented dev
PostgreSQL host/database and a storage account in `rg-olga-dev-malaysiawest`.
The subscription defaults to `AZURE_SUBSCRIPTION_ID`, then the active Azure CLI
subscription. Storage is discovered from `ca-olga-core-api-dev`'s configured Blob
endpoint and the dev resource group. If the endpoint is not a plain environment
value, discovery requires exactly one storage account in that group. Ambiguous
discovery stops; optional `-SubscriptionId` and `-StorageAccountName` overrides
are available. It does not change the application privacy workflow.

Run from a trusted host with private database connectivity, PowerShell 7, `psql`,
Azure CLI and an existing Azure login with Blob data delete permissions. Configure
`PGUSER`, `PGPASSFILE` and, when needed, `PGSSLROOTCERT`. TLS uses `verify-full`.
No credentials belong in this script or in command arguments.

```powershell
./scripts/Delete-DevAccount.ps1 -MemberId mem_example
```

Review the row counts. Stop **all writers**, including API, worker, NLP and queue
consumers. Isolate/drain already-published member work before resuming services;
deleting database outbox rows cannot retract messages already on Service Bus.
Then rerun the same command with `-Execute -ServicesStopped`. These switches are
an explicit acknowledgement; the script does not stop Azure resources for you.
Use the container overrides if the deployed profile containers differ.

The reset removes shared relationship/conversation records reached by foreign
keys, including peers' messages and attachments in those conversations. Shared
events and peers' registrations survive; host/inviter references are cleared.
It never follows a reference to delete a second member. It includes member ID
columns and ops replay payloads even where the schema has no foreign key.
Foreign-key constraints and triggers remain enabled. Unknown dependencies or FK
cycles fail the database transaction rather than disabling integrity checks.

The schema is maintained outside this repository. The script discovers primary
keys and FK dependencies from the deployed schema. Tables without supported
primary keys or dependencies outside the application schemas fail closed when
referenced. Preview takes exclusive table locks briefly; do it during dev
maintenance. Analytics pseudonyms have no member mapping here, so their presence
blocks the operation until externally mapped analytics data is erased.

Blob deletion precedes the final database transaction. If a blob operation fails,
database rows remain available for a retry; previously deleted blobs cannot be
rolled back. Keep writers stopped and rerun after fixing the failure. Azure
soft-deleted objects, retained backups, immutable storage, external identity
providers, Notification Hub installations, logs and published queue messages
require their separate retention/provider cleanup. This script does not claim
irreversible removal of those external copies. It deletes current blobs,
snapshots and prior live versions without weakening account retention settings.

Validation in this change is static only. Validate execution in a disposable dev
dataset using the preview command above, then the explicit execute switches;
confirm the member ID is absent and the expected peer/shared records survive.
