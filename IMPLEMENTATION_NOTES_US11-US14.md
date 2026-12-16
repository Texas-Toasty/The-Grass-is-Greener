# US-11 through US-14 implementation notes

## Implemented
- Crew Member daily job view scoped to that employee's assignments, with property address, schedule window, service category, and property instructions. Billing and payment fields are not included in the crew view.
- Crew Member and Crew Leader status updates for Scheduled, In Progress, Completed, and Delayed. Completion requires notes and records `CompletedAt`.
- Service Hold accounts are flagged in the crew view and cannot be updated by crew staff. Office Administrators can clear a hold from `/office/crew`; suspended appointments are returned to Scheduled.
- Crew Leaders see assignments for their own crew, assign jobs only to active members of that crew, and can view status and completion notes.
- Crew reports support equipment issues, property damage, safety concerns, and Crew Leader performance reports. Reports are retained in `CrewReports` and shown to Office Administration at `/office/crew`.
- Development seed data now includes a Crew Leader, Crew Member, crew, and assignment of active unassigned appointments.

## Notifications
Completion notices now go through `INotificationService` (the outbox from US-08/09/10), so they appear in `NotificationLogs`. In development nothing is actually emailed; a real email/SMS gateway (SI-03) is still to be connected. Failures (missing or invalid email) are audited and Office Administration can resend from `/office/crew`.

## Integration with US-08/09/10
- Schedule-concern reports (`ScheduleEditSuggestion`) are excluded from `/office/crew`; they belong to `/office/schedule-concerns`.
- Demo crew data is owned by `SchedulingDemoSeeder`; Jamie Chen is a member of Crew 1.
- Crew roles land on `/crew`; `/crew/concerns` remains the schedule-concern page.

## Verification
The source was reviewed for consistency, but a .NET SDK is not installed in this execution environment, so `dotnet build`, migrations, and runtime tests could not be run here. No database schema changes were introduced, so this work needs no EF Core migration.

## Development sign-in accounts
- Office Administrator: `olivia.martin@grassisgreener.example`
- Crew Leader: `carlos.rivera@grassisgreener.example`
- Crew Member: `jamie.chen@grassisgreener.example`

The existing development quick sign-in is email-only and is not production authentication.
