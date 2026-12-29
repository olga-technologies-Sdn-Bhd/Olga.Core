# OLGA SCI Mobile Integration Contract v1.0

Status: implementation handoff  
Date: 22 November 2026  
Audience: OLGA mobile development and QA teams

## 1. Integration boundary

The mobile application uses two public APIs:

| API | Mobile responsibility |
|---|---|
| Core API | Ventures, imported contacts, invitations, SCI summary/contact list, reach-out recommendations, relationship outcomes, privacy preference, connections and in-app notifications |
| NLP API | Primary-intent preview, save and history |

Do not call workers, PostgreSQL, Service Bus, `/v1/internal/*`, `/v1/admin/*`, `/v1/matches/score-pair`, or `/v1/normalize` from mobile.

Configure environment-specific values; never hard-code URLs:

```text
CORE_API_BASE_URL=https://<core-host>
NLP_API_BASE_URL=https://<nlp-host>
```

Runtime API descriptions:

```text
Core: {CORE_API_BASE_URL}/swagger/v1/swagger.json
NLP:  {NLP_API_BASE_URL}/openapi/v1.json
```

## 2. Common HTTP contract

- JSON property names use `snake_case`.
- Dates are ISO-8601 timestamps with an offset; send UTC where possible.
- Always send `Accept: application/json` and, for JSON bodies, `Content-Type: application/json`.
- Member routes require the opaque bearer session issued by Core after verified sign-in. Core and NLP validate the same session database. Missing, expired, or revoked sessions return 401; `X-Member-Id` is ignored. Admin routes use separate workforce Entra tokens, scopes, roles, and database access checks.
- Generate a new `Idempotency-Key` for each logical mutation. Reuse it only when retrying the identical request. Maximum length is 128 characters.
- Preserve opaque cursors exactly. Never decode or construct them in mobile.
- Persist returned ETags and send `If-Match` when updating the same resource.
- Capture `X-Correlation-Id` in client logs and support reports.
- Do not calculate SCI, bands, layers, goals or match scores in mobile. Render server values.

Error body (`application/problem+json`):

```json
{
  "code": "RESOURCE_STATE_CONFLICT",
  "message": "The request is invalid or cannot be completed in its current state.",
  "correlation_id": "server-correlation-id",
  "field_errors": null,
  "details": null
}
```

Recommended handling:

| HTTP | Mobile handling |
|---|---|
| 400 | Show validated request error; do not retry unchanged input |
| 403 | Show unavailable/forbidden state |
| 404 | Remove stale local reference or refresh parent screen |
| 409 | Refresh state; for ETag conflicts, show the latest server value |
| 429 | Respect `Retry-After` |
| 503 | Retry with capped exponential backoff and the same idempotency key |

## 3. Primary intent flow

During business onboarding, collect and confirm both OFFER and WANT, create or reuse the member's venture, preview the complete set and submit it through the existing primary-intent endpoints. Import phone contacts only after the member explicitly chooses to import and grants permission. Import before submitting the primary intent so the first scoring job sees those contacts. No invitation is sent by importing. Imported contacts awaiting usable scoring evidence appear in Repository with a null score, and contribute only to the Repository and total contact counts.

One primary intent is required. A semantic tag change is allowed at most once every 24 hours. Rewording while keeping the same canonical tags is allowed. Always preview before saving.

### 3.1 Create or select a venture — Core

```http
POST /v1/ventures
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
```

```json
{
  "venture_id": "venture_<client-generated-id>",
  "name": "Acme Growth",
  "organization_id": null,
  "industry_code": "technology",
  "stage_code": null,
  "revenue_band_code": null,
  "team_size_band_code": null,
  "geography_codes": ["MY"]
}
```

Related reads:

```text
GET /v1/ventures
GET /v1/ventures/{venture_id}
```

### 3.2 Preview — NLP

This endpoint is replay-safe and does not require an idempotency key.

```http
POST /v1/primary-intents/preview
Authorization: Bearer <session_token>
```

```json
{
  "offer_text": "I help manufacturers automate procurement.",
  "want_text": "I want introductions to regional manufacturers.",
  "tags": ["Manufacturing", "Procurement", "Malaysia"]
}
```

Response:

```json
{
  "canonical_tags": ["malaysia", "manufacturing", "procurement"],
  "tag_fingerprint": "<64-character-hash>",
  "previewed_at": "2026-11-22T10:00:00Z",
  "preview_text": "You offer: ..."
}
```

Show `preview_text` to the member. Pass `canonical_tags`, `tag_fingerprint`, and `previewed_at` back unchanged when saving.

Limits: offer and want text are each 1–4,000 characters; 1–50 distinct tags; each canonical tag is at most 64 characters.

### 3.3 Save — NLP

The `intent_set_id` must be identical to the `Idempotency-Key`. This one request creates or updates the offer and want intents; mobile must not call `/v1/intents` separately for this flow.

```http
POST /v1/venture-intent-sets
Authorization: Bearer <session_token>
Idempotency-Key: intentset_<client-generated-id>
```

```json
{
  "intent_set_id": "intentset_<client-generated-id>",
  "venture_id": "venture_<id>",
  "offer_intent_id": "intent_offer_<stable-id>",
  "want_intent_id": "intent_want_<stable-id>",
  "offer_text": "I help manufacturers automate procurement.",
  "want_text": "I want introductions to regional manufacturers.",
  "expires_at": "9999-12-31T00:00:00Z",
  "structured_intent": {
    "tags": ["malaysia", "manufacturing", "procurement"]
  },
  "category": null,
  "industry": "manufacturing",
  "geography": "MY",
  "language": "en",
  "tags": ["malaysia", "manufacturing", "procurement"],
  "tag_fingerprint": "<value-from-preview>",
  "previewed_at": "<value-from-preview>"
}
```

Expected response: `202 Accepted`, with `projection_status: "RECALCULATING"`.

After saving:

1. Keep the previous SCI visible with a recalculating indicator.
2. Poll `GET /v1/sci/summary` on Core every 3–5 seconds while `projection_status` is not `READY`.
3. Stop after 60 seconds and offer manual refresh; background processing may continue.
4. When ready, refresh summary, contacts and reach-out recommendations.

A second semantic change inside 24 hours returns `409 RESOURCE_STATE_CONFLICT`. Keep the existing intent and tell the member when they can try again. Do not implement the 24-hour decision locally.

History:

```text
GET /v1/primary-intents/history?limit=50&cursor=<opaque_cursor>
```

## 4. SCI dashboard — Core

### Summary and goal

```text
GET /v1/sci/summary
```

Use the response ETag for caching. Important fields:

- `sci_count`: active connections in the Network band, including estimated matches of 30 or above.
- `potential_count`, `waitlist_count`, `repository_count`, `total_contact_count`, `core_count`.
- Read `intent_status` first. Offer setup for MISSING, wait for PROCESSING, and offer a review for FAILED. Only show score refresh for a pending save or RECALCULATING. When scoring has FAILED, POST `/v1/sci/retry` with an Idempotency-Key.
- `projection_version`: use to detect a completed refresh.
- `READY` at version `0` with a null `published_projection_version` is the initial state before scoring. Work Setup is optional. After the first Offer and Want submission, wait for a newer ready version before clearing the pending save.
- `goal`: null for company/event-organiser ownership; otherwise render server-provided value and milestones.
- Never cap the displayed SCI at 1,500. Display `1,742` as `1,742`.

The API already returns whole-number scores. Bands are:

| Rounded score | Band |
|---:|---|
| `< 10` | `REPOSITORY` |
| `10–29` | `WAITLIST` |
| `30+` | `NETWORK` and eligible to count in SCI when Connected |

The mobile tab and dashboard are labelled SCI / Social Capital Index. The `NETWORK` band is displayed as High match, while Waitlist and Repository retain their names. The dashboard links directly to its Waitlist with the server's `waitlist_count`.

The in-app notification feed includes `SCI_WAITLIST_ENTERED` and `SCI_WAITLIST_EXITED` with `resource_type: "CONTACT_LINK"`, the affected link ID as `resource_id`, and `contact_label` for the owner's display. Movement notices are emitted once per score-band change, including the initial scored entry into Waitlist. They require database migration `019_waitlist_notifications.sql`, included in the combined DEV script `deploy/development/OLGA_SCI_Meetings_And_Waitlist.sql`. No score thresholds or SCI eligibility rules are changed.

### SCI contacts

```text
GET /v1/sci/contacts?limit=50&cursor=<opaque_cursor>
GET /v1/sci/contacts?contact_member_id=<member_id>&limit=1
GET /v1/sci/contacts?link_id=<link_id>&limit=1
```

Use `band=WAITLIST`, `band=NETWORK` or `band=REPOSITORY` to page active contacts in that band directly. Reset the cursor when the band changes. Omit `band` for the complete contact list, including applicable history.

Use response flags as the authority:

- `counts_in_sci`
- `counts_in_potential`
- `is_estimated`
- `projection_state`
- `frozen_at` / `freeze_reason`
- `layer_code`, `layer_ordinal`, `outcome_points`, `last_activity_at`

The optional `contact_member_id` filter returns only the caller's active connection to that member. Keep discovery relevance separate from SCI. An empty result provides no SCI score.
Use `link_id` to refresh a saved reminder from the caller's current SCI list, including imported contacts without a member ID. If a verified duplicate is hidden, `resolved_from_link_id` identifies the original import and the item contains the active connection. Keep private reminder notes under their original key. An empty result means the saved link is no longer visible.

Supported lifecycle values are `ESTIMATED`, `INVITED`, `JOINED`, `REQUEST_PENDING`, `CONNECTED`, and `REMOVED`. Removed/blocked history may remain visible as frozen history but must not be treated as active.

### Reach-out recommendations

Initial dashboard call:

```text
GET /v1/sci/reach-out?limit=3
```

Show the first three results. Show “See more” only when `next_cursor` is present, then request the next page using that cursor. Rank by the returned order; do not re-sort locally.

## 5. Imported contacts and invitations — Core

### Import contacts

```http
POST /v1/contacts/imports
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
```

```json
{
  "contacts": [
    {
      "contact_record_id": "contact_<client-generated-id>",
      "link_id": "link_<client-generated-id>",
      "label": "Priya Sharma",
      "email": "priya@example.com",
      "phone": null,
      "job_title": "Operations Director",
      "company": "Example Manufacturing",
      "industry": "manufacturing",
      "city": "Kuala Lumpur"
    }
  ]
}
```

Only name/label, phone, email, job title, company, industry and city may be collected. Do not collect notes, social profiles, photographs or other fields. Omit `retention_days`; retention is a backend policy, not a mobile choice.

Estimated scores are capped at 85. An active connection with an estimated Network score of at least 30 counts in SCI. Show the estimate label and use the server-provided `counts_in_sci` flag. Imported contacts are private to their importer.

List and delete:

```text
GET    /v1/contacts?limit=50&cursor=<opaque_cursor>
DELETE /v1/contacts/{link_id}
```

### Invite batch

```http
POST /v1/invite-batches
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
```

```json
{
  "batch_id": "batch_<client-generated-id>",
  "venture_id": "venture_<id>",
  "link_ids": ["link_<id>"],
  "expires_in_days": 14
}
```

Related operations:

```text
GET  /v1/invite-batches/{batch_id}
POST /v1/invitations/{invitation_id}/resend
POST /v1/invitations/{invitation_id}/revoke
POST /v1/invitations/{token}/open       (no Idempotency-Key required)
POST /v1/invitations/{token}/accept
GET  /v1/me/invitations?limit=50&cursor={opaque_cursor}
POST /v1/me/invitations/{invitation_id}/accept
```

Omit the cursor on the first page. With a limit or cursor, the response contains
`items` and an optional `next_cursor`. Send that cursor URL-encoded and unchanged
until it is absent or null. The limit is 1–100. Calls without query parameters
retain the original array response of up to 50 invitations for older clients.

Keep the last successful page visible when a refresh fails and offer a retry.
A pending SCI link can return to `JOINED` after request expiry. A decline stays
private through the original expiry. The app should use the server lifecycle.

Do not show an accepted member who originally imported them.

## 6. Connections, removal and blocking — Core

```text
POST   /v1/connection-requests
PATCH  /v1/connection-requests/{request_id}
GET    /v1/connections
DELETE /v1/connections/{connection_id}
POST   /v1/members/block
DELETE /v1/members/block/{member_id}
GET    /v1/me/blocks
```

All mutations require `Idempotency-Key`. A block or removal immediately excludes the contact from active SCI and layers. Unblocking does not reconnect members; a new connection flow is required. Declines and blocks must not generate user-visible notifications.

Already-connected members can send further event Commits using the same creation and acceptance routes. Each accepted repeat Commit reuses the existing connection and chat while recording its own meeting identity. See [Meeting outcomes and contact interaction history](MEETING_OUTCOMES_MOBILE_INTEGRATION.md#meeting-again-with-a-connected-contact) for the mobile flow and SCI behavior.

## 7. Verified relationship outcomes — Core

Create an outcome only for a Connected member:

```http
POST /v1/relationship-outcomes
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
```

```json
{
  "outcome_id": "outcome_<client-generated-id>",
  "contact_member_id": "<connected-member-id>",
  "outcome_type": "MEETING",
  "occurred_at": "2026-11-22T09:00:00Z",
  "result_type": null
}
```

`outcome_type` is `MEETING`, `INTRODUCTION`, or `RESULT`. `result_type` is required only for `RESULT` and is at most 32 characters.

Decision:

```http
POST /v1/relationship-outcomes/{outcome_id}/decisions
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
```

```json
{ "decision": "CONFIRM" }
```

Decisions are `CONFIRM`, `DENY`, or `WITHDRAW`. A result earns points only after both members confirm. Confirmation deadlines are returned by the API: meeting 7 days, introduction 14 days, result 30 days. Verified outcomes remain valid for 12 months and may be withdrawn within 30 days.

## 8. In-app notifications and push — Core

Feed:

```text
GET /v1/notifications?limit=20&cursor=<opaque_cursor>
```

Register or revoke a mobile device:

```text
PUT    /v1/me/devices/{device_id}
DELETE /v1/me/devices/{device_id}
```

Registration body:

```json
{
  "platform": "IOS",
  "app_version": "1.0.0",
  "push_provider": "APNS",
  "push_token": "<token>"
}
```

Android uses `platform: "ANDROID"` and `push_provider: "FCM"`.

Update a notification preference:

```http
PATCH /v1/me/notification-preferences
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
```

```json
{
  "purpose_code": "<server-supported-purpose>",
  "push_enabled": true,
  "email_enabled": false,
  "quiet_start_local": "22:00:00",
  "quiet_end_local": "08:00:00",
  "timezone_id": "Asia/Kuala_Lumpur"
}
```

There is no WhatsApp or SMS notification channel in Phase 1.

## 9. Discovery privacy — Core

Phone and email discovery both default to on when no preference exists. Saved choices take precedence. Read before editing.

```text
GET /v1/me/discovery-preference
```

Update using the ETag returned in the response/header:

```http
PUT /v1/me/discovery-preference
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
If-Match: "<etag>"
```

```json
{
  "find_by_phone": true,
  "find_by_email": true
}
```

### Contact matching and invitation eligibility

Before displaying the invitation picker, call `POST /v1/contacts/matches` with an `Idempotency-Key` and up to 500 contact references per call. Send every usable phone number and email, including secondary entries. Show profiles only from `matches`. Remove every contact associated with any `ineligible_refs` entry from the picker, including duplicates. These references can include suppressed contacts or members who cannot be displayed. Never label them as members based on exclusion alone. If the check fails, retry before offering invitations.

Google and Apple sign-in can supply a verified email, including an Apple relay address. The API retains a masked hint and lookup hash without enabling email login. An explicitly registered email takes precedence. Existing accounts acquire the hint on their next sign-in with a verified provider email.

For a request from a phone address-book match, send `from_phone_contact: true`. Use `GET /v1/connections` for the original `connected_at` and `connection_source` values. The source can be `PHONE_CONTACT`, `EVENT`, `GO_LIVE`, `INVITATION` or `GENERAL`. Use `event_name` when available. Later meetings belong in the interaction history.

### Intent visibility ("My intent – shown to people I've met")

Field `INTENT` controls who sees the member's intent on their profile. Audiences are `CONNECTED` (default, switch on) and `PRIVATE` (switch off; only the member sees it). A field that was never saved returns the default with ETag `"0"` and no `updated_at`.

```http
GET /v1/me/field-visibility
Authorization: Bearer <session_token>
```

```json
{
  "items": [
    { "field_code": "INTENT", "audience": "CONNECTED", "e_tag": "\"0\"" }
  ],
  "e_tag": "\"0\""
}
```

Save with the item's ETag (`"0"` before the first save):

```http
PUT /v1/me/field-visibility/INTENT
Authorization: Bearer <session_token>
Idempotency-Key: <new_key>
If-Match: "<etag>"
```

```json
{ "audience": "PRIVATE" }
```

Response `200`, with the new ETag in the body and the `ETag` header:

```json
{ "field_code": "INTENT", "audience": "PRIVATE", "updated_at": "2026-12-15T10:00:00+00:00", "e_tag": "\"1\"" }
```

| Status | Code | Meaning |
|---:|---|---|
| 400 | `FIELD_VISIBILITY_INVALID` | Unknown field, or an audience other than `CONNECTED`/`PRIVATE` |
| 412 | `ETAG_MISMATCH` | Stale or malformed `If-Match`: reload with GET and retry |
| 428 | `IF_MATCH_REQUIRED` | `If-Match` missing |

`GET /v1/members/{member_id}` now includes an optional `intent` when the viewer may see it:

```json
"intent": { "text": "Meet university leaders to roll out AI workforce programmes", "updated_at": "2026-12-14T09:30:00+00:00" }
```

- Shown to the member themself, and to a connected member with no block in either direction while the audience is `CONNECTED`.
- Otherwise the field is absent (never `null`), so a viewer can't tell whether an intent exists.
- `intent` is the member's latest live intent (`MATCH_READY`, not expired), preferring what they are looking for (`WANT`) over what they offer (`OFFER`). `updated_at` is when that intent was created.

## 10. Client refresh strategy

- On foreground/resume: refresh SCI summary and notification first page.
- After intent save: poll summary until `READY`, then refresh contacts and reach-out.
- After connection, removal, block or outcome decision: refresh summary and affected contact.
- For paged lists, refresh from the first page; do not reuse an old cursor after a mutation.
- The optional incremental endpoint `GET /v1/sync/changes` may be used by the existing app sync layer, but it does not replace authoritative resource reads.
- Never optimistically add to SCI. Wait for the server projection.

### Refresh feedback

- Keep the last confirmed SCI value visible throughout recalculation; never replace it with zero or block navigation.
- On Home and SCI, show the inline status **Refreshing your SCI…** while the projection is not `READY`, or a saved intent is still waiting for a newer projection version. An old `READY` response must not end that wait.
- After 60 seconds, use **Still refreshing. You can keep exploring.** with **Check again**. Continue checking every 30 seconds while that screen is focused and foregrounded. The action restarts the faster 3–5 second checks.
- When ready, clear the status and refresh affected lists from their first page. Display the returned count even if it did not change; recalculation does not guarantee an increase.
- While ready, Home and SCI check the summary every 15 seconds while focused and foregrounded, so changes from other members are picked up without leaving the screen. Refetch lists only when the summary changes. Pause checks in the background and refresh on return.
- Keep the initial SCI skeleton until the first load finishes. Announce status changes politely to screen readers, without a popup or success toast.

### Chat push deduplication

Chat push data includes `message_id` alongside `conversation_id`. Deduplicate foreground alerts by signed-in member and message ID. SignalR refreshes chat data and must not raise a second local alert for the same message. On iOS, remote chat pushes use the in-app banner while foregrounded; the native delegate must not also show a system banner. Local Nearby alerts retain their native presentation.

Apply database migration `022_chat_push_delivery.sql` before deploying the worker. The durable per-message/recipient/device claim is recorded before provider submission; an uncertain or interrupted send is not retried. This avoids repeated alerts but can miss a push. Messages remain authoritative through REST/sync.

## 11. Backend contract gaps affecting mobile

These are backend/API gaps, not mobile workarounds:

1. The notification feed returns template/resource metadata but no display title/body, and there is no read/dismiss mutation. Mobile cannot implement a complete notification inbox without an agreed local template catalogue or an API enhancement.
2. Accepted Commit confirmations and contact interaction history now have member-facing retrieval and response endpoints. See [Meeting outcomes and contact interaction history](MEETING_OUTCOMES_MOBILE_INTEGRATION.md) for the separate mobile contract. Manually created outcomes are available in the contact history through their outcome IDs.
3. GET `/v1/me/primary-intent` returns the signed-in member's status and, when ready, the saved Offer, Want, venture, tags and ETag. DELETE on this route requires If-Match and Idempotency-Key. Stop sharing before removal.
4. Primary submission keeps the timestamp field for compatibility. NLP assigns 9999-12-31 UTC independently of session expiry. Only saving primary goals activates SCI. Temporary Want edits never call the venture endpoint.
5. Notification purposes INTENT_MISSING and INTENT_REVIEW route to Your goals. Review reminders default to on and respect saved opt-outs. The inbox excludes resolved reminders.
6. Security is enforced through Core-issued member sessions. Never substitute a caller-supplied member ID for authentication.

Do not hide these gaps with client-only state. Complete the affected screens after the corresponding API contracts are agreed.

## 12. Mobile acceptance checks

- A returned score of 30 appears in Network and may count only when `counts_in_sci` is true.
- An estimated 53% Network match counts once after connection. An unconnected estimate remains potential. A later confirmed score replaces the estimate.
- Pending/imported/invited contacts never increment SCI.
- The second semantic intent change within 24 hours shows the server conflict and preserves the current intent.
- A one-sided meeting confirmation shows zero points.
- SCI 1,742 displays as 1,742, without a 1,500 cap.
- A removed or blocked contact leaves active SCI immediately and appears only as server-provided frozen history.
- Initial reach-out displays three items; “See more” uses `next_cursor`.
- Quiet hours and notification toggles use the member's selected IANA timezone.
- No screen calls admin, internal, worker or database interfaces.
