# Contacts

> **TL;DR**: `agent.Contacts.SendEmailAsync(subject, body)` emails every notification contact of the agent's tenant (Agent Studio → Contacts), one email each. Works from workflows and activities.

## What Are Contacts?

Contacts are the people a tenant admin lists in Agent Studio → Contacts to receive notifications. An agent can email all of them, for example when one of its runs fails. The agent writes the subject and body; the server sends them through the tenant's SMTP settings (or the server default).

- The tenant is always the one the agent is authenticated for (for a system-scoped agent, the tenant of the current workflow/activity). An agent can never email another tenant's contacts.
- Each contact gets their own email, so recipients never see each other's addresses.
- The body is plain text.

## Quick Start

```csharp
var recipients = await XiansContext.CurrentAgent.Contacts.SendEmailAsync(
    "[Xians] Nightly import failed",
    "The nightly import failed at 02:00 UTC. See the agent logs for details.");

// recipients == 0 when the tenant has no contacts or no email server is configured
```

## Workflows vs Activities

| Called from | What happens |
|-------------|--------------|
| Workflow | Runs as the built-in `ContactActivities.SendContactEmailAsync` activity (2 min timeout, up to 3 attempts) |
| Activity / other code | Calls the server directly over HTTP |

## Errors

| Situation | Activity / direct call | Workflow |
|-----------|------------------------|----------|
| Empty subject or body | `ArgumentException` | `ArgumentException` (before the activity is scheduled) |
| Server rejects the request (4xx) | `HttpRequestException` with `StatusCode` | `ActivityFailureException`, **not retried** |
| Server error (5xx) / network error | `HttpRequestException` | `ActivityFailureException` after the retries |

A rejected request is never retried, so contacts don't get the same email twice.

## Best Practices

- **Treat notifications as best-effort.** Catch failures so a notification problem never fails the run itself.
- **Keep secrets and customer data out of the body.** Everything you send is emailed as-is to every contact.
- **Keep the subject short and on one line.** The server replaces line breaks and caps the length.

## Server API

`POST /api/agent/contacts/email` with `{ "subject": "...", "body": "..." }` → `200 { "recipients": <count> }`.
