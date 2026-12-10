# Go-live guide — Automatic database migrations

> **Branch:** `master` (backend only — the frontend is not part of this release)
> **Smoke-test migration:** `20261210180000_TestDummyMigration`
> **Production's last migration today:** `20261210120000_AddEmployeeSalaryPayments` (applied by hand, 2026-12-10)

After this release, **deploying is all it takes**: the API applies any pending EF migration
itself when it starts. No more `azure_migration_*.sql` scripts.

---

## What changes

| | Before | After |
|---|---|---|
| Schema changes in production | Hand-run SQL script in Azure Query editor | Applied by the API on startup |
| A migration fails | — | The new deploy never goes live; the previous one keeps serving |
| Kill switch | — | Railway variable `Database__MigrateOnStartup=false` |
| Seeding | Development only | Development only (unchanged) |

Pieces:

- **`Wefaaq.Dal/DatabaseMigrator.cs`**: runs on every startup: repairs the history (once), then applies pending migrations and logs each step with a `[Migrations]` prefix.
- **History repair (one-time).** Production's `__EFMigrationsHistory` is missing the first three migrations, and records `AddNameToRecordsAndLicenses` under a wrong id (`20260401000000_AddNameFieldsToRecordsAndLicenses`). The schema is all there, only the bookkeeping is off. On the first start the repair:
  - records the 4 missing ids as applied,
  - deletes the wrong one.

  It only acts when the tables and columns really exist. After that it never does anything again; on dev and fresh databases it does nothing.
- **`/health`** + **`railway.toml` healthcheck.** Railway switches traffic only once `/health` answers. The app answers only after its migrations succeed, so a failed migration can't take the site down.
- **`TestDummyMigration`**: creates a throwaway table and drops it. It proves the production login is allowed to change the schema, and leaves one history row as evidence. It touches nothing the app uses.
- **Tests**:
  - `MigrationsTests` fails the build if the model and the migrations disagree. Proven: a probe property made it fail.
  - `docs assets/rehearse-auto-migrations.ps1` runs the real startup against LocalDB in five scenarios (below).

---

## Tested (2026-12-10, LocalDB, real API startup in non-Development mode)

| Scenario | Result |
|---|---|
| 1. Fresh empty database | ✅ all 21 migrations applied, no repair |
| 2. History shaped **exactly like production today** (17 rows incl. the wrong id) | ✅ repaired (+4, −1), then applied only `TestDummyMigration`; existing data untouched; no leftover table |
| 3. Restart | ✅ "Database is up to date — nothing to apply" |
| 4. `Database__MigrateOnStartup=false` | ✅ skipped; switching back on applies it |
| 5. A failing migration | ✅ app exits with an error, never becomes healthy, failed migration rolled back |

---

## Before you deploy

- [ ] **Production history hasn't changed since 2026-12-10.** In Azure Query editor:
  ```sql
  SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;
  ```
  Expected: **17 rows**, ending with `20261210120000_AddEmployeeSalaryPayments`, and including `20260401000000_AddNameFieldsToRecordsAndLicenses`.
  If you ran any other SQL script since, stop and re-check before deploying.
- [ ] **Backups are on**: Azure Portal → SQL database → *Backups*. Point-in-time restore should be available. This is your undo for anything a migration might do.
- [ ] **Railway variables**: `Database__MigrateOnStartup` is **not** set (or is `true`).
- [ ] **(Optional, 2 min) Re-run the rehearsal:**
  ```powershell
  cd "D:\Projects\Wefaaq Project\Wefaaq Backend"
  powershell -ExecutionPolicy Bypass -File ".\docs assets\rehearse-auto-migrations.ps1"
  ```
  Expected last line: `ALL SCENARIOS PASSED`.
- [ ] `dotnet test Wefaaq.Tests` passes.

## Deploy

```powershell
cd "D:\Projects\Wefaaq Project\Wefaaq Backend"
git checkout master; git push        # ← Railway deploys
```

The frontend is unchanged; nothing to deploy there.

Railway → API service → **Deploy logs**. Expect, in order:

```
[Migrations] Target database: <your server> / WefaaqDb_Prod
[Migrations] Repairing migration history recorded by the old SQL scripts
[Migrations] Migration history repaired. Recorded as applied: 20251006161258_InitialCreate, 20251010192544_UpdateClientOrganizationRelationship, 20251123225029_add-user, 20260325210815_AddNameToRecordsAndLicenses. Removed: 20260401000000_AddNameFieldsToRecordsAndLicenses
[Migrations] Applying 1 pending migration(s): 20261210180000_TestDummyMigration
[Migrations] Applied 1 migration(s) — database is up to date
```

Then the deploy turns **Active** (healthcheck passed).

## Verify

```sql
-- 21 rows = 17 today + 4 repaired − 1 wrong id + 1 dummy (= the 21 migrations in the code)
SELECT COUNT(*) FROM __EFMigrationsHistory;

-- The smoke test ran:
SELECT * FROM __EFMigrationsHistory WHERE MigrationId = '20261210180000_TestDummyMigration';   -- 1 row

-- The wrong id is gone, the right one is there:
SELECT MigrationId FROM __EFMigrationsHistory
WHERE MigrationId IN ('20260401000000_AddNameFieldsToRecordsAndLicenses',
                      '20260325210815_AddNameToRecordsAndLicenses');                         -- only the 2026-03-25 one

-- No leftover from the smoke test:
SELECT OBJECT_ID('__MigrationSmokeTest');                                                     -- NULL
```

Then open the site and click around: login, clients, salaries.

---

## If it goes wrong

**What you'll see:** Railway marks the new deploy **Failed** (healthcheck never passed), the previous deploy keeps serving, and the logs show `[Migrations] Database migration failed` plus the SQL error.

| Error in the log | Cause | Fix |
|---|---|---|
| `CREATE TABLE permission denied` / `User does not have permission` | The app's DB login (Railway `CONNECTION_STRING`) may not change the schema | Grant it: `ALTER ROLE db_ddladmin ADD MEMBER [<login user>];` (run as admin), then redeploy |
| `There is already an object named …` | Production history differs from what the repair expects | Don't retry blindly. Send me the log + the history query result |
| Anything else | | Set Railway variable `Database__MigrateOnStartup=false` → redeploy (unblocks the release), then investigate |

The history repair runs in its own transaction before the migrations. If something after it fails, the repaired history rows stay. That's harmless: they only describe schema that already exists.

**Rollback of the code:** revert the commits on `master` and push. The old code ignores the extra history rows.

---

## After go-live: the new workflow

1. Change the model → add a migration (`dotnet ef migrations add …`, or hand-author it while Visual Studio holds the DLLs, as before).
2. `dotnet test`: `MigrationsTests` fails if the snapshot doesn't match the model.
3. Run the API locally: the dev database migrates on startup.
4. Push `master` → production migrates itself on deploy. **No SQL script.**

Notes:

- **Merging `feature/user_permissions_phase2` later:** its migration `20261126071555_AddOperationsScopeToUser` is older than the ones on master but not in production. EF applies any migration missing from the history regardless of order, so it applies on that deploy. Merge `WefaaqContextModelSnapshot.cs` carefully, and `MigrationsTests` will catch a bad merge.
- **Destructive migrations** (dropping or renaming columns): review the generated `Up()` before merging. EF sometimes turns a rename into drop + add, which loses the data. Production backups are the only undo.
- **Keep one API instance.** Two instances starting together would both try to migrate (EF 8 has no lock).
