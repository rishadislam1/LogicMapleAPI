# Local accounts

Use the local HTTPS Compose proxy. The existing --migrate-directory command also applies the Accounts migration using ConnectionStrings__Postgres. Accounts__Mailpit=true enables only mail:1025. Copy the code from Mailpit into the verification or password reset form within 30 minutes. The API has no production mail transport. Keep Mailpit private. Persist and protect Data Protection keys before any shared deployment. A key loss invalidates cookies and email codes.

Register, verify and enable an authenticator at /me/settings. Keep recovery codes offline. A recovery login removes the old authenticator and all sessions. Re-enrol and sign in with MFA to restore staff privileges.

To bootstrap the first owner locally, set Bootstrap__Email to that account's address in the shell. Run this once from the API repository against the local development stack.

```sh
docker compose run --rm -e ASPNETCORE_ENVIRONMENT=Development -e Bootstrap__Email api --bootstrap-owner
```

The command grants owner to the existing verified MFA member, records bootstrap-owner and revokes sessions in one transaction. No password is supplied. Sign in again. Never expose the command as an HTTP endpoint.

Policy names match the application roles. Staff require a session with MFA. Pass a Scope resource to product-manager, project-manager, developer and project-client policies. Membership in client alone grants no project access. New accounts receive student only. No public role assignment endpoint exists.

Use GET /v1/auth/csrf with credentials before each mutation and return the token in X-CSRF. Fetch a new token after identity changes. Session cookies expire after eight hours. No authentication secrets belong in URLs or browser storage.

For rollback, stop writers and back up the accounts schema. Revert the application changes together. Only on a disposable database run dotnet tool run dotnet-ef database update 0 --project Modules/Accounts/Infrastructure with ConnectionStrings__Postgres set. This deletes account data including the bootstrap audit.
