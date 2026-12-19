# Module conventions

Domain has no application, infrastructure, HTTP, EF or Redis references. Application depends on Domain and owns use cases and ports. Infrastructure references Application and implements its ports. Hosts compose scopes and translate errors. BoundaryTests checks assembly names and unused declared references. The independent Contracts project distinguishes university programmes, learning courses, licensed tools and Studio projects even when their GUIDs match.

From the API repository, install the template with `dotnet new install ./templates/module`. Generate a bounded context in its own directory with `dotnet new logicmaple-module -n Example -o Modules/Example`. Use a PascalCase name and add its own boundary tests before inclusion in the solution.

## Directory v1

The immutable unique code accepts two ASCII letters, trimmed and uppercased. This validates syntax only. It does not establish real coverage. English and Bangla names are required. Drafts can be edited or published. Published records can be edited or archived. Archive is terminal. Revision starts at one and advances once per successful command. The server supplies UTC via TimeProvider.

GET /v1/countries returns only published rows in code order. Use limit 1–100 (default 20) and the previous next code as the exclusive after cursor. POST creates a draft. PUT /v1/countries/{code} supplies both names, the expected revision and the target state. Both writes require an authenticated identity with the permission claim directory.countries.manage. Without a trusted authentication provider the host denies writes. No header, demo account or public bootstrap grants access. The integration test supplies a principal only inside TestServer.

Each command uses one scoped DirectoryDb. CountryStore checks revision with optimistic concurrency before inserting CountryChanged records in the same PostgreSQL transaction. The event key is country ID plus revision. A failed event insert rolls back the aggregate. The [Directory worker](../infra/jobs.md) consumes the module's transactional outbox. Other modules must not read these tables directly.

## Migrations and verification

The separate migrate-directory job runs after the local probe migration. It uses ConnectionStrings__Postgres and must complete before the API starts. The API never migrates on an ordinary HTTP start. History is directory."__EFMigrationsHistory". The EF Core 10 provider, relational package and local dotnet-ef tool are locked for net10.0.

From the API root with ConnectionStrings__Postgres targeting a dedicated local database, run:

```sh
dotnet tool restore
dotnet tool run dotnet-ef migrations has-pending-model-changes --project Modules/Directory/Infrastructure
dotnet run --project LogicMapleAPI --no-launch-profile -- --migrate-directory
```

Before rollback stop API writers and back up both tables. On a disposable database only, `dotnet tool run dotnet-ef database update 0 --project Modules/Directory/Infrastructure` drops changes then countries. The schema and empty history remain. Reapply before restarting. Never roll back a populated database without a verified recovery plan.

Set DIRECTORY_TEST_POSTGRES to a disposable PostgreSQL admin connection with CREATEDB. Run `dotnet test LogicMapleAPI.slnx`. The integration test creates a uniquely named database and drops only that database in finally. Without the variable it reports a skip. For client generation see the web repository's codegen/README.md.
