# SampleContext

Keep aggregate invariants, strongly typed keys and events in Domain. Application owns command authorization, validation, time and storage ports. Infrastructure implements those ports, with its own DbContext, PostgreSQL schema and schema-local migration history. Only the API or worker composes implementations. Cross-module messages use explicit immutable contracts.

Before adding this module to the solution, name its schema, define a transaction per command and add dependency tests following tests/BoundaryTests.cs. Review generated migrations and exercise their inverse against an empty, isolated database.
