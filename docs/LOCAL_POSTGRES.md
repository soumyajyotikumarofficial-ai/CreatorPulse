# Local PostgreSQL 16

The Windows launcher selects the local PostgreSQL database after a successful migration creates `artifacts/pg-local/user/migrated`. The launcher starts the dedicated instance when needed. The PostgreSQL endpoint is 127.0.0.1 port 55433, database creatorpulse, login creatorpulse_app. The Windows PostgreSQL service and Docker Compose are independent.

Use `scripts/start-local.ps1` as before. A direct API launch without a connection string still uses SQLite. For other PostgreSQL installations provide ConnectionStrings__DefaultConnection beginning with Host= and set Timezone=UTC. Use a dedicated empty database owned by the app role. PostgreSQL initializes a versioned baseline from the EF model plus reporting tables in PostgresSchema.cs. Future changes require a PostgreSQL upgrade step alongside SQLite migrations.

Keep the ignored artifacts/pg-local directory private and backed up. It contains PostgreSQL data and local credentials. Keep the original ASP.NET Data Protection keys under the same Windows user. The import copies protected social credentials without decrypting them.

## Migration commands from the project root

Stop API writers before migrating. This installation uses the dedicated local cluster in artifacts/pg-local/user/data and its generated administrator password file. Do not run the import against a populated target.

```powershell
dotnet build backend/src/CreatorPulse.API -o artifacts/pg-local/build
python scripts/migrate-postgres.py
python scripts/migrate-postgres.py --check-only
```

The source is backend/src/CreatorPulse.API/creatorpulse.db opened read-only. SQLite metadata stays in SQLite. Application rows are copied in one transaction using PostgreSQL COPY. Local SQLite and PostgreSQL do not mirror subsequent writes.

After stopping the app, stop the dedicated server with the following command.

```powershell
& "C:\Program Files\PostgreSQL\16\bin\pg_ctl.exe" stop -D artifacts/pg-local/user/data -m fast
```

To switch the launcher back to its previous configuration while the app is stopped, rename the migrated marker to migrated.disabled. Changes made in PostgreSQL will remain in PostgreSQL.
