# Rehearsal of automatic migrations on a throwaway LocalDB database.
# Runs the REAL API startup (the non-Development path Railway uses) in five scenarios:
#   1. fresh database          2. database shaped exactly like production's history
#   3. restart (nothing to do) 4. Database__MigrateOnStartup=false   5. failing migration
#
# Safety: ASPNETCORE_ENVIRONMENT=Rehearsal (appsettings.Production.json is never loaded) and
# CONNECTION_STRING points at LocalDB, so nothing here can reach the production database.
#
# Run:  powershell -ExecutionPolicy Bypass -File ".\docs assets\rehearse-auto-migrations.ps1"
# Needs: SQL Server LocalDB + sqlcmd (both ship with Visual Studio). Takes about 2 minutes.

$ErrorActionPreference = 'Stop'
$scratch = Join-Path $env:TEMP 'wefaaq-migration-rehearsal'
$apiDir  = (Resolve-Path (Join-Path $PSScriptRoot '..\Wefaaq.Api')).Path
$build   = Join-Path $scratch 'rehearsal-build'
$logs    = Join-Path $scratch 'rehearsal-logs'
$server  = '(localdb)\MSSQLLocalDB'
$db      = 'WefaaqMigrationRehearsal'
$cs      = "Server=$server;Database=$db;Trusted_Connection=True;TrustServerCertificate=True;"
$port    = 5099
$script:failures = 0

New-Item -ItemType Directory -Force $logs | Out-Null

function Sql([string]$query, [string]$database = $db) {
    $out = & sqlcmd -S $server -E -d $database -b -h -1 -W -Q "SET NOCOUNT ON; $query"
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed: $query`n$out" }
    return ($out | Where-Object { $_ -ne '' })
}

function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Output "  PASS  $name" }
    else { Write-Output "  FAIL  $name $detail"; $script:failures++ }
}

function Get-MigrationHistory() { @(Sql "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId") }

# Starts the API, waits until /health answers or the process exits, then stops it.
function Run-Api([string]$label, [hashtable]$extraEnv = @{}) {
    $out = Join-Path $logs "$label.out.log"
    $err = Join-Path $logs "$label.err.log"
    $env:ASPNETCORE_ENVIRONMENT = 'Rehearsal'
    $env:CONNECTION_STRING = $cs
    $env:PORT = "$port"
    foreach ($k in $extraEnv.Keys) { Set-Item "env:$k" $extraEnv[$k] }

    $p = Start-Process -FilePath 'dotnet' -ArgumentList "`"$build\Wefaaq.Api.dll`"" `
        -WorkingDirectory $apiDir -RedirectStandardOutput $out -RedirectStandardError $err `
        -NoNewWindow -PassThru

    $healthy = $false
    $deadline = (Get-Date).AddSeconds(150)
    while ((Get-Date) -lt $deadline -and -not $p.HasExited) {
        try {
            $r = Invoke-WebRequest -Uri "http://localhost:$port/health" -UseBasicParsing -TimeoutSec 3
            if ($r.StatusCode -eq 200) { $healthy = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 700
    }

    $exited = $p.HasExited
    if (-not $exited) { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }

    foreach ($k in @('ASPNETCORE_ENVIRONMENT', 'CONNECTION_STRING', 'PORT') + @($extraEnv.Keys)) {
        Remove-Item "env:$k" -ErrorAction SilentlyContinue
    }

    $log = (Get-Content $out -Raw -ErrorAction SilentlyContinue) + (Get-Content $err -Raw -ErrorAction SilentlyContinue)
    return [pscustomobject]@{ Healthy = $healthy; Exited = $exited; ExitCode = $(if ($exited) { $p.ExitCode } else { $null }); Log = "$log" }
}

$early = @('20251006161258_InitialCreate', '20251010192544_UpdateClientOrganizationRelationship', '20251123225029_add-user')
$names = '20260325210815_AddNameToRecordsAndLicenses'
$misnamed = '20260401000000_AddNameFieldsToRecordsAndLicenses'
$dummy = '20261210180000_TestDummyMigration'
$salary = '20261210120000_AddEmployeeSalaryPayments'

Write-Output "== Build"
& dotnet build "$apiDir\Wefaaq.Api.csproj" -c Release -o $build -nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Write-Output "== Reset rehearsal database"
Sql "IF DB_ID(N'$db') IS NOT NULL BEGIN ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$db]; END" 'master' | Out-Null

# -- 1. Fresh database: every migration from scratch --------------------------
Write-Output "== 1. Fresh database"
$r = Run-Api '1-fresh'
$h = Get-MigrationHistory
Check 'app became healthy' $r.Healthy ($r.Log | Select-Object -Last 1)
Check 'all migrations applied (incl. salary + dummy)' (($h -contains $salary) -and ($h -contains $dummy) -and ($h -contains $early[0])) "count=$($h.Count)"
Check 'no repair on a fresh database' (-not ($r.Log -match 'Repairing migration history'))
Check 'smoke-test table left nothing behind' ((Sql "SELECT COUNT(*) FROM sys.tables WHERE name = N'__MigrationSmokeTest'") -eq '0')
$total = $h.Count
Write-Output "     ($total migrations in history)"

# -- 2. Production-shaped history: the real go-live ---------------------------
Write-Output "== 2. Production-shaped database (history exactly like prod today)"
$inList = (($early + $names + $dummy) | ForEach-Object { "N'$_'" }) -join ','
Sql "DELETE FROM __EFMigrationsHistory WHERE MigrationId IN ($inList); INSERT INTO __EFMigrationsHistory VALUES (N'$misnamed', N'8.0.0');" | Out-Null
$prodLike = Get-MigrationHistory
Check 'setup mirrors prod (17 rows, misnamed row present, dummy pending)' (($prodLike.Count -eq ($total - 4)) -and ($prodLike -contains $misnamed) -and -not ($prodLike -contains $dummy)) "count=$($prodLike.Count)"
Sql "INSERT INTO ExternalEmployees (Id, Name, Salary, IsDeleted) VALUES (NEWID(), N'Rehearsal data row', 1234, 0)" | Out-Null

$r = Run-Api '2-prod-like'
$h = Get-MigrationHistory
Check 'app became healthy' $r.Healthy ($r.Log | Select-Object -Last 1)
Check 'history repaired (logged)' ($r.Log -match 'Migration history repaired')
Check 'only TestDummyMigration applied' ($r.Log -match "Applying 1 pending migration\(s\): $dummy")
Check 'early + names rows recorded' ((($early + $names) | Where-Object { $h -notcontains $_ }).Count -eq 0)
Check 'misnamed row removed' (-not ($h -contains $misnamed))
Check 'history complete' ($h.Count -eq $total) "count=$($h.Count)"
Check 'existing data untouched' ((Sql "SELECT COUNT(*) FROM ExternalEmployees WHERE Name = N'Rehearsal data row' AND Salary = 1234") -eq '1')

# -- 3. Restart: nothing to do ------------------------------------------------
Write-Output "== 3. Restart (idempotent)"
$r = Run-Api '3-restart'
Check 'app became healthy' $r.Healthy
Check 'reports up to date' ($r.Log -match 'Database is up to date')
Check 'no repair the second time' (-not ($r.Log -match 'Repairing migration history'))
Check 'history unchanged' ((Get-MigrationHistory).Count -eq $total)

# -- 4. Kill switch -----------------------------------------------------------
Write-Output "== 4. Database__MigrateOnStartup=false"
Sql "DELETE FROM __EFMigrationsHistory WHERE MigrationId = N'$dummy'" | Out-Null
$r = Run-Api '4-killswitch' @{ 'Database__MigrateOnStartup' = 'false' }
Check 'app became healthy' $r.Healthy
Check 'logged skip' ($r.Log -match 'Skipped')
Check 'pending migration left alone' (-not ((Get-MigrationHistory) -contains $dummy))
$r = Run-Api '4b-switch-back-on'
Check 'switching back on applies it' (((Get-MigrationHistory) -contains $dummy) -and $r.Healthy)

# -- 5. A failing migration must stop the app ---------------------------------
Write-Output "== 5. Failing migration (fail fast)"
Sql "DELETE FROM __EFMigrationsHistory WHERE MigrationId = N'20261013095731_AddRents'" | Out-Null
$r = Run-Api '5-failing'
Check 'app never became healthy' (-not $r.Healthy)
Check 'process exited with an error' ($r.Exited -and $r.ExitCode -ne 0) "exited=$($r.Exited) code=$($r.ExitCode)"
Check 'logged the failure' ($r.Log -match 'Database migration failed')
Check 'failed migration rolled back (not recorded)' (-not ((Get-MigrationHistory) -contains '20261013095731_AddRents'))
Sql "INSERT INTO __EFMigrationsHistory VALUES (N'20261013095731_AddRents', N'8.0.0')" | Out-Null

Write-Output "== Cleanup"
Sql "ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$db];" 'master' | Out-Null

Write-Output ""
if ($script:failures -eq 0) { Write-Output "ALL SCENARIOS PASSED" } else { Write-Output "$($script:failures) CHECK(S) FAILED - logs in $logs" }
