# Meeting outcomes and contact interaction history

This contract covers post-Commit meeting confirmations, private meeting outcomes and the latest relationship activity on connected contacts. It extends the [SCI mobile integration](SCI_MOBILE_INTEGRATION.md). All routes are authenticated member routes under `/v1` and JSON uses `snake_case`.

## 1. Notification and recovery flow

At 9 AM Malaysia time the next day, Core queues one `MEETING_CONFIRM` push per member for eligible unanswered Commits accepted the previous local day. It also queues an in-app notification for each eligible unanswered Commit. The member has seven days from acceptance to answer. Either participant may answer independently.

The push has `type: "meeting_confirm"`, `resource_type: "CONNECTION_REQUEST"`, and `resource_id` equal to the accepted Commit ID. `request_id`, `member_id`, `event_id` and `conversation_id` may also be included. When multiple meetings are pending, the push may name one contact and count others. Its destination should be the pending list. Older queued pushes may have `resource_type: "CONNECTION"`; open the pending list for those too.

`GET /v1/notifications` includes actionable meeting notifications with `purpose_code: "MEETING_CONFIRM"`, `resource_type: "CONNECTION_REQUEST"`, `resource_id` (Commit ID) and `event_name`. Open the meeting detail using the Commit ID. The notification disappears from this list after the requesting member responds, the confirmation window closes or the relationship becomes ineligible. Dismissing a push leaves the response pending.

Recover the actionable list after sign-in, restart, or a push tap:

```http
GET /v1/meeting-confirmations?limit=20&cursor=<opaque_cursor>
```

Restore a specific meeting:

```http
GET /v1/meeting-confirmations/{commit_id}
```

The server returns the caller's current state, even if that caller already responded. A member outside the eligible connected relationship receives 404. The pending list includes accepted Commits as soon as they are eligible for a response, independently of notification delivery or opt-out.

## 2. Submit the meeting response

Ask “Did you meet [contact name]?” with Yes and No choices. For Yes, offer the optional outcome question “What came out of your meeting?” and a Skip action. Send the final selection as one atomic request, including Yes when the optional question is skipped.

```http
POST /v1/meeting-confirmations/{commit_id}/responses
Content-Type: application/json
Idempotency-Key: <unique-key-for-this-response>
```

```json
{
  "decision": "CONFIRM",
  "meeting_result_code": "FOLLOW_UP"
}
```

For No, send `{"decision":"DENY"}`. For Yes without a qualitative outcome, send `{"decision":"CONFIRM"}`. The server creates a single shared `MEETING` relationship outcome for the accepted Commit and records the member's response. The second member contributes to that same outcome.

| `meeting_result_code` | Suggested display label |
|---|---|
| `GOT_TO_KNOW` | Got to know each other |
| `FOLLOW_UP` | Agreed to follow up |
| `BUSINESS_OPPORTUNITY` | Explored a business opportunity |
| `INTRODUCTION` | Offered or received an introduction |
| `COLLABORATION` | Started a collaboration |
| `NO_FURTHER_ACTION` | No further action |
| `STRONG_FIT` | Strong fit, next steps agreed |
| `USEFUL` | Useful, no next step yet |
| `NOT_A_FIT` | Not a fit |

The code belongs to the responding member and is private. The other participant receives their own code. Qualitative selections describe the meeting and have no effect on SCI scoring or the type of the shared `MEETING` outcome.

The existing mobile `MeetingOutcomeScreen` can retain its three current ratings by mapping `strong` to `STRONG_FIT`, `useful` to `USEFUL`, and `not_fit` to `NOT_A_FIT`. Replace the generic outcome creation call for these Commit prompts with the response call above. Key pending prompts by `commit_id` rather than member ID or conversation activity time. Existing device-local free-text notes are outside this contract.

Each member creates one immutable Yes/No response per Commit. Retry the exact request using the same `Idempotency-Key`. The response includes current shared verification state, which may have advanced since the first request. A second submission with a different key receives 409. The optional qualitative choice must be included before the first submission. For verified outcomes, the existing withdrawal endpoint and its 30-day window remain available.

## 3. Interaction response

The POST, meeting detail, pending list, contact history and contact summaries use the same interaction representation. Example after the caller confirms:

```json
{
  "interaction_id": "commit_meeting_2ab313d779605a413766624c3d7a1af2",
  "contact_member_id": "member_sarah",
  "contact_name": "Sarah Tan",
  "outcome_id": "commit_meeting_2ab313d779605a413766624c3d7a1af2",
  "commit_id": "cmt_example",
  "event_id": "event_example",
  "event_name": "KL Founders Networking Event",
  "outcome_type": "MEETING",
  "status": "PENDING",
  "occurred_at": "2026-12-19T10:00:00Z",
  "confirmation_due_at": "2026-12-26T10:00:00Z",
  "verified_at": null,
  "valid_until": null,
  "own_decision": "CONFIRM",
  "meeting_result_code": "FOLLOW_UP",
  "result_type": null,
  "can_respond": false,
  "etag": "\"2\""
}
```

- `interaction_id` is stable before and after the first response. Use it as the contact-history item key. `commit_id` identifies the accepted Commit and is required for the meeting-response route.
- `outcome_id` and `etag` are null before the first response. Once an outcome exists, `etag` uses its `row_version`. The create-only member response is serialized by Core and requires an idempotency key. The meeting detail and response endpoints also return an HTTP ETag when one exists.
- `occurred_at` for a Commit is its recorded acceptance time. Use it as the meeting's date/context. Core has no separate actual meeting timestamp.
- `own_decision` is null until this member responds. The shared `status` may already be `DENIED` when the other participant answers No; the caller may still submit their own response before the deadline if `can_respond` is true.
- `meeting_result_code` is the caller's optional private result. `result_type` belongs to existing `RESULT` outcomes. `event_id`, `event_name` and `commit_id` are null for manually recorded legacy outcomes.

| `status` / caller response | Suggested meeting state |
|---|---|
| `PENDING`, `own_decision=null` | Awaiting your response |
| `PENDING`, `own_decision=CONFIRM` | Met · Awaiting confirmation |
| `VERIFIED` | Meeting confirmed |
| `DENIED`, `own_decision=DENY` | Meeting did not happen |
| `DENIED`, `own_decision=CONFIRM` | Met · Confirmation unsuccessful |
| `DENIED`, `own_decision=null`, `can_respond=true` | Awaiting your response |
| `DENIED`, `own_decision=null`, `can_respond=false` | Confirmation closed |
| `EXPIRED`, `verified_at=null` | Confirmation expired |
| `EXPIRED`, `verified_at` present | Previously confirmed |
| `WITHDRAWN` | Confirmation withdrawn |
| `CORRECTED` | Outcome corrected |

Use `can_respond` to decide whether to display Yes/No. A `CONFIRM` from one person is not a mutually verified meeting. A `DENIED` shared outcome never earns SCI points. Historical verification can remain visible after points expire.

## 4. Contact summary and history

Both existing contact-list endpoints now return an optional `last_interaction` object matching the interaction response above.

```http
GET /v1/sci/contacts?limit=50&cursor=<opaque_cursor>
GET /v1/contacts?limit=50&cursor=<opaque_cursor>
```

For connected contacts with activity, display the type, date, meeting state and the caller's qualitative label when present. For contacts without an eligible interaction, the field is null (or omitted by serialization). Existing SCI score, layer, outcome points and `last_activity_at` continue to use the established SCI projection semantics.

Open the contact timeline using its **member ID**, as returned by `contact_member_id`:

```http
GET /v1/contacts/{contact_member_id}/interactions?limit=20&cursor=<opaque_cursor>
```

The response is `{ "items": [...], "next_cursor": "..." }`. Order is newest `occurred_at` first and then interaction ID descending. Use the returned cursor verbatim. The maximum page size is 100. The timeline includes accepted Commits and existing `MEETING`, `INTRODUCTION`, and `RESULT` outcomes. Earlier outcomes without Commit linkage remain separate timeline entries. The timeline returns eligible active connected relationships only. Removed and blocked contacts continue to use existing SCI lifecycle and frozen-history behavior.

### Meeting again with a connected contact

Connected members retain their one-to-one conversation and can continue to chat before, during and after any subsequent Commit. Chat remains available after the event or Live Mode ends, subject to the existing active-connection and chat authorization rules. There is no need to create a new connection or re-accept a friendship.

For another meeting at an eligible event, use the existing Commit creation and acceptance routes with a fresh idempotency key:

```http
POST /v1/connection-requests
Content-Type: application/json
Idempotency-Key: <new-commit-key>
```

```json
{
  "recipient_member_id": "member_sarah",
  "context_id": "event_example",
  "plan": { "where": { "type": "THEIR_CHOICE" }, "when": "NEXT_BREAK" }
}
```

The event registration, sender Live Mode, blocked-member, pending-request, decline and Commit quota rules continue to apply. A general connection request without an event context still returns `CONNECTION_EXISTS` for an already-connected pair. The recipient can accept or decline a subsequent Commit while the existing chat remains available.

```http
PATCH /v1/connection-requests/{new_commit_id}
Idempotency-Key: <new-accept-key>
Content-Type: application/json
```

```json
{ "decision": "ACCEPT" }
```

Acceptance returns the existing `connection_id` and `conversation_id`. Every Commit has its own `request_id` and plan, and the chat shows the latest accepted plan while retaining its messages and permissions. Retry using the same idempotency key. If acceptance returns `COMMIT_NOT_PENDING`, reload the Commit list to recover its saved state. SCI continues through the existing verification flow: each mutually confirmed meeting earns one point per participant.

Both `connection_accepted` and `meeting_time` pushes for repeat Commits include the existing `conversation_id`, the specific `request_id` and `resource_type: "CONNECTION_REQUEST"`. The mobile client can refresh the existing chat and outgoing Commit list after tapping the push. Enable the repeat-Commit action for known contacts in the eligible event flow, while leaving the chat action available. Remove any existing already-connected restriction on that event Commit action. Use the server's pending confirmations as the source of meeting-response cards.

The mobile SCI contact page exposes Meet again during an active event Live Mode session and reuses the existing Commit form. Updates reads pending Commit confirmations from the server, with Yes and No responses. The existing outcome screen saves its optional rating against that Commit, and the contact page displays the latest interaction and paginated history.

Ordinary manually recorded meetings outside a Commit continue through `POST /v1/relationship-outcomes` and `POST /v1/relationship-outcomes/{outcome_id}/decisions`. The timeline can recover their outcome IDs and caller decisions.

After a successful response, refresh the pending list, notification center, affected contact list/history and SCI summary. Re-fetch the detail after returning from the background to pick up the other participant's confirmation. Normal SCI projection refresh behavior is unchanged.

## 5. Errors and recovery

| HTTP status | Error code | Client handling |
|---|---|---|
| 400 | `MEETING_RESPONSE_INVALID` | Validate decisions and optional result code |
| 400 | `IDEMPOTENCY_KEY_REQUIRED` | Use a unique key for the response |
| 400 | `RELATIONSHIP_INTERACTION_QUERY_INVALID` / `RELATIONSHIP_INTERACTION_CURSOR_INVALID` | Correct the query or reload first page |
| 404 | `MEETING_NOT_FOUND` | Remove stale item and reload the list |
| 409 | `MEETING_ALREADY_RESPONDED` | Retrieve meeting detail and show saved response |
| 409 | `RELATIONSHIP_OUTCOME_NOT_PENDING` | Refresh meeting state; deadline may have passed |
| 409 | `IDEMPOTENCY_KEY_REUSED` | Reload state and use the original key for its original payload only |
| 409 | `MEETING_RESPONSE_REQUIRED` | Submit the response using the Commit route |

## 6. Mobile acceptance checks

- Restart before responding and recover the same pending Commit from the list and detail route.
- Confirm from one participant. They see their own qualitative selection, the other participant stays actionable, and SCI outcome points remain zero.
- Confirm from the second participant. Both see a verified meeting and SCI grants the established one meeting point per participant exactly once.
- Deny first, then confirm from the other side. Both responses remain recorded and neither member earns points.
- Retry a response with the same key and payload; verify a single outcome and one confirmation record for each participant. Changed payload/key and simultaneous cross-member requests must not create duplicate meeting outcomes or points.
- Record two distinct meetings with the same contact and verify separately ordered history, intact earlier outcomes and independent verification. Accepted Commits are independently keyed even when other outcomes exist for the same pair.
- Send and accept a new Commit between already-connected members. Confirm the original connection, chat, messages and participants are retained, then send a message while another Commit is pending and after it is declined. The SCI score and outcome points must change only through existing SCI updates and verified outcomes.
- Confirm a meeting with no qualitative selection and with `NO_FURTHER_ACTION`.
- Verify expiry, withdrawal, blocked/removed contact visibility, cursor pagination and the unchanged SCI projections for legacy manual outcomes.

## 7. Backend deployment dependency

Apply the database project's migrations 017, 018 and 019 after migration 016, before the matching Core API and worker. For development, run the single guarded `deploy/development/OLGA_SCI_Meetings_And_Waitlist.sql` script, which applies all three in order. The full PostgreSQL setup includes all three schema bodies. Existing historical outcomes are linked to a Commit only when the participants and millisecond-precision acceptance timestamp uniquely match. Other legacy outcomes remain standalone history. Existing SCI configuration and awarded points remain valid.
