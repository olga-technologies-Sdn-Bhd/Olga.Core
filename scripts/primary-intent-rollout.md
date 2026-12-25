# Primary goals and Go Live rollout

Use the four sibling repositories from the same release. There is no automatic production migration.

The primary intent is member-owned. Its current Offer and Want are readable through GET /v1/me/primary-intent. These goals use a year-9999 compatibility timestamp. The event and general matching copies remain temporary. A session Want edit never calls the permanent save endpoint. Changing the permanent tags is still limited to once per 24 hours. Removing the current pair requires confirmation and its ETag. Removal clears current scores, retaining prior snapshots, relationship history and connections.

Event and Anywhere start at 60 minutes by default, selectable in one-minute steps from 5 through 120. Nearby uses the Anywhere duration and requires a fresh online eligibility check. The server caps event extensions at the earlier of event close or two hours since activation. A live Anywhere refresh can only keep or shorten its deadline.

The phone schedules a local warning five minutes before expiry and shows an in-app prompt. A five-minute session shows the prompt immediately. The phone can delay or block notifications. The session Want is kept in the member's encrypted device cache and can be reused for ten minutes after natural expiry. Dismissal, an early stop or an event ending prevents reuse. Go live again opens the usual review and confirmation with the current permanent Offer. It never starts sharing automatically.

## Production order for the existing database

**Database and repair → NLP API and worker → Core API and worker → mobile UI.** Keep public access closed until the release checks pass. The SQL package contains the six files below. Run one file at a time. Steps 04 and 05 are repeated deliberately.

### Before the release

- Record the approved commits, previous API and worker revision names and image digests. Confirm a usable Azure PostgreSQL restore point and record the UTC cutover time. Keep writes quiet during migration and repair. Check push configuration and who is eligible to receive notifications.
- Complete the CI checks below. Rehearse the 030 to 031 upgrade in staging. Use the full setup only for a new test database. Production-target guards on the repair scripts are intentional.
- Both backend repositories deploy to PRD on a push to `main`. Hold those merges until the appropriate step. Pull request checks can run first. Manual dispatch of `build-test-deploy.yml` defaults to `dev`. Choose the approved ref and `prd` if using manual dispatch. Use one deployment trigger per service.
- Use a fresh DBeaver connection to the writable PostgreSQL 17 database `olga_connect_prod` as the migration identity with TLS verification. Use Execute SQL Script (Alt+X), stop on the first error, show results and notices, and allow the SQL files to manage their own transactions. Disable any client setting that commits after individual statements. Start each script with no transaction open.

### Database

| Step | File | Proceed only when |
|---|---|---|
| 01 | `primary-intent-prd-preflight.sql` | Read-only. Check the server and database. Confirm migration history through 030 and inspect `next_action`. Stop on any STOP result or SQL error. If 030 is missing, resolve the missing migrations in order before restarting here. |
| 02 | `sci-onboarding-impact.sql` | Read-only. Save the counts of active profiles, missing states, pending history and stalled scores. These are the pre-release counts. |
| 03 | `031_primary_intent.sql` from the database repository | Only for `APPLY_031`. Run the complete migration once. **It commits schema and policy changes immediately on success.** For `VERIFY_EXISTING_031`, confirm this release's migration was already applied and skip to 04. Object names alone do not verify the exact revision. |
| 04 | `primary-intent-prd-verify.sql` | Read-only. Every Boolean in the first result must be true. Record the SCI, session and reminder counts. Missing state and finite expiry counts can be nonzero before repair. |
| 05 | `repair-all-primary-intents-prd.sql` | First run unchanged. Review before/after counts, the initialized, extended, skipped and legacy notices, and `still_missing`. Investigate unexplained skips or counts before committing. |
| 06 | `limit-legacy-live-prd.sql` | Optional. Skip when both over-limit counts from 04 are zero. This ends existing over-limit sessions. Anywhere uses `updated_at` as an estimate because there was no reliable start time. Review the two counts separately before applying. |

**Apply 05 and, only if required, 06 independently.** Both previews execute writes and take locks. Their final `ROLLBACK;` undoes those writes. If the preview is correct and changes are needed, make a separate working copy, replace only its last `ROLLBACK;` with `COMMIT;` and rerun the entire copy. A standalone commit after a preview has no effect. Preview counts can change if other writes occur between runs.

After 05, rerun the original rollback copy. Expect zero further initializations and extensions. The all-user script includes eligible Sree records. Never run the separate Sree repair alongside it. Existing projections, job history and ambiguous cases are protected. Members supply their own missing goals.

Repeat **04 and 02** after the data steps. Expect zero unexplained missing states or ready pairs with finite expiry. Check failed and stalled counts individually. A missing intent is valid for a member who skipped setup. Confirm that any over-limit sessions were intentionally retained or closed. Inspect `eligible` and `not_queued` by channel before enabling Core. Stop if outreach would be inappropriate for pre-launch accounts.

### Services and mobile

1. **Olga.Nlp** — Deploy the approved release with GitHub Actions `build-test-deploy` for `prd`. It updates the API and then the NLP worker. Wait for the workflow, a healthy API and a healthy running worker. From an authorized network check HTTP 200 from [NLP health](https://ca-olga-nlp-api-prod.blueground-4e984cd4.malaysiawest.azurecontainerapps.io/health) and [NLP readiness](https://ca-olga-nlp-api-prod.blueground-4e984cd4.malaysiawest.azurecontainerapps.io/ready).
2. **Olga.Core** — Deploy its `build-test-deploy` for `prd` once NLP passes. It updates the API and then the Core worker. Check the workflow, [Core health](https://ca-olga-core-api-prod.blueground-4e984cd4.malaysiawest.azurecontainerapps.io/health), [Core readiness](https://ca-olga-core-api-prod.blueground-4e984cd4.malaysiawest.azurecontainerapps.io/ready) and a running worker. Both readiness routes should return HTTP 200 and status `ready`. Check logs for reminder and SCI recovery errors. The Core worker can enqueue on startup and every five minutes, including in-app notices when push is disabled. Review 04 again after a pass. Suppressed reminders can be intentional. Never manually insert notifications or scoring jobs as a routine release step.
3. **olga-ui** — Use the current signed production builds from the mobile repository. Increment the platform build numbers as needed. For Android configure `OLGA_UPLOAD_KEY_PROPERTIES`, run `npm run build:android:prod` and upload the signed AAB to Play internal testing. On the signing Mac run `npm run ios:archive:prod` and upload through Xcode Organizer for TestFlight. Verify the current release with the checks below before public distribution. No additional database script is needed after mobile.

### If a step fails

Stop the release. On SQL failure, execute `ROLLBACK;` in the same session if the transaction is still open, then repeat 01 and inspect the actual state. A completed commit cannot be rolled back this way. If a backend release fails, withhold mobile distribution and check both revisions because an API update can succeed before the worker fails. Use the recorded API and worker images to restore the affected service together after confirming schema compatibility. If reverting both services, revert Core before NLP. A committed database issue needs a reviewed forward repair or a separately planned point-in-time restore. Do not drop the schema or run a full setup on PRD.

## CI checks

Use a disposable PostgreSQL 17 database ending in `_test`, with the full setup and test community. From the Core repository in PowerShell, set OLGA_SCI_TEST_POSTGRES to its connection string in CI. Use existing restored dependencies.

```powershell
if (-not $env:OLGA_SCI_TEST_POSTGRES) { throw 'Missing disposable SCI test connection' }
dotnet test .\Olga.Core.slnx --no-restore
dotnet test ..\Olga.Nlp\Olga.Nlp.sln --no-restore
Push-Location ..\olga-mobile-ui\olga-ui
npx --no-install tsc --noEmit
npm test -- --runInBand liveExpiry.test.ts liveNotification.test.ts
npm test -- --runInBand
Pop-Location
```

Check signup with Skip, one reminder per channel, preference opt-out, return from setup, a session edit, and stop/restart. Verify the original goals and score version remain unchanged by session edits. Exercise 5, 37 and 120 minutes and reject 121. Verify a second start or extension never passes two hours from activation or event end. On both mobile platforms check Bluetooth stops on timeout and stays off after restart. Exercise a failed embedding separately from a dead scoring job. Scoring failures must leave ready goals usable.

On iOS and Android check the warning with the app open, backgrounded, and notifications denied. Try extension, early stop, signing out, and tapping an old alert. Confirm combined Nearby and Anywhere sharing produces one warning. Edit a temporary Want, keep it, let sharing expire and reopen on the same phone. Check the review shows that Want, requires a new confirmation and leaves permanent goals unchanged. Verify an event that has closed offers no restart.
