<#
.SYNOPSIS
    Downloads the latest PTJournal backup from Google Cloud Storage and restores it on the Secondary SQL Server.

.DESCRIPTION
    Intended to run ONLY on the Secondary Windows server (2024-12-M710Q) — NEVER on Primary (2026-02-M900).
    1. Enforces exact host safety guards (blocks Primary, checks Secondary hostname).
    2. Atomically downloads the .bak file from Google Cloud Storage via deployment/GcsBackupTool (.NET 9).
    3. Verifies backup integrity via RESTORE VERIFYONLY WITH CHECKSUM BEFORE touching IIS or the live DB.
    4. Stops IIS AppPool 'PTJournal' to prevent connection races during SINGLE_USER mode.
    5. Restores PTJournal with REPLACE and dynamic MOVE clauses matching SQL Server default paths.
    6. Restores MULTI_USER and remaps [IIS APPPOOL\PTJournal] to the local server's Windows login SID.
    7. Always restarts IIS AppPool 'PTJournal' in a finally block and runs an end-to-end API smoke check.
#>

[CmdletBinding()]
param(
    [string]$DatabaseName = 'PTJournal',
    [string]$SqlInstance = '.\SQL2022',
    [string]$RestoreDirectory = 'C:\Bin\db-restore\PTJournal',
    [string]$BucketName = 'pwujczyk-pt-db-backup',
    [string]$ObjectName = 'ptjournal.bak',
    [string]$KeyFile = '',
    [string]$ToolProject = '',
    [string]$IisAppPoolName = 'PTJournal',
    [string]$IisLoginName = 'IIS APPPOOL\PTJournal',
    [string]$ForbiddenHostName = '2026-02-M900',
    [string]$ExpectedHostName = '2024-12-M710Q',
    [string]$SmokeCheckUrl = 'http://localhost:8008/api/Debug/ServerName',
    [switch]$SkipHostCheck
)

$ErrorActionPreference = 'Stop'

function Resolve-RestoreKeyFile {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitPath)) {
            throw "Specified GCS reader key file does not exist: $ExplicitPath"
        }
        return (Resolve-Path -LiteralPath $ExplicitPath).Path
    }

    if (-not [string]::IsNullOrWhiteSpace($env:GCS_BACKUP_READER_KEY_FILE) -and (Test-Path -LiteralPath $env:GCS_BACKUP_READER_KEY_FILE)) {
        return (Resolve-Path -LiteralPath $env:GCS_BACKUP_READER_KEY_FILE).Path
    }

    $candidates = @(
        'C:\Bin\GitHub\Home.Configuration\PT-pwujczyk-pt-db-backup-reader.json'
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    throw ("Could not find GCS reader service account key. Configure GitHub secret " +
        "'GCS_BACKUP_READER_KEY' or place 'PT-pwujczyk-pt-db-backup-reader.json' in " +
        "'C:\Bin\GitHub\Home.Configuration\'.")
}

function Grant-SqlServiceFolderAccess {
    param(
        [string]$DirectoryPath,
        [string]$InstanceName,
        [string]$Permission = 'R'
    )

    $serviceAccount = 'NT Service\MSSQLSERVER'
    if ($InstanceName -match '\\([^\\]+)$') {
        $serviceAccount = 'NT Service\MSSQL$' + $Matches[1]
    }

    $prevPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & icacls $DirectoryPath /grant "${serviceAccount}:(OI)(CI)$Permission" /Q 2>&1 | Out-Null
    }
    catch {
        Write-Warning "Could not adjust ACL for '$serviceAccount' on '$DirectoryPath' (continuing): $_"
    }
    finally {
        $ErrorActionPreference = $prevPreference
        $global:LASTEXITCODE = 0
    }
}

function New-SqlConnectionString {
    param([string]$InstanceName)

    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $builder['Data Source'] = $InstanceName
    $builder['Initial Catalog'] = 'master'
    $builder['Integrated Security'] = $true
    try {
        $builder['TrustServerCertificate'] = $true
    }
    catch {}
    return $builder.ConnectionString
}

function Invoke-SqlNonQuery {
    param(
        [string]$ConnectionString,
        [string]$Sql,
        [int]$TimeoutSeconds = 0
    )

    $conn = New-Object System.Data.SqlClient.SqlConnection($ConnectionString)
    try {
        $conn.Open()
        $cmd = New-Object System.Data.SqlClient.SqlCommand($Sql, $conn)
        $cmd.CommandTimeout = $TimeoutSeconds
        $null = $cmd.ExecuteNonQuery()
    }
    finally {
        $conn.Close()
        $conn.Dispose()
    }
}

function Invoke-SqlScalar {
    param(
        [string]$ConnectionString,
        [string]$Sql,
        [int]$TimeoutSeconds = 60
    )

    $conn = New-Object System.Data.SqlClient.SqlConnection($ConnectionString)
    try {
        $conn.Open()
        $cmd = New-Object System.Data.SqlClient.SqlCommand($Sql, $conn)
        $cmd.CommandTimeout = $TimeoutSeconds
        return $cmd.ExecuteScalar()
    }
    finally {
        $conn.Close()
        $conn.Dispose()
    }
}

function Stop-IisAppPoolIfRunning {
    param([string]$AppPoolName)

    if ([string]::IsNullOrWhiteSpace($AppPoolName)) {
        return $false
    }

    $appcmd = Join-Path $env:SystemRoot 'system32\inetsrv\appcmd.exe'
    if (-not (Test-Path -LiteralPath $appcmd)) {
        Write-Warning "appcmd.exe not found at '$appcmd'; skipping IIS AppPool stop."
        return $false
    }

    $prevPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $listOutput = (& $appcmd list apppool /name:"$AppPoolName" 2>&1) | Out-String
        $listExitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prevPreference
        $global:LASTEXITCODE = 0
    }

    if ($listExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($listOutput)) {
        Write-Warning "IIS AppPool '$AppPoolName' was not found; skipping stop."
        return $false
    }

    if ($listOutput -match 'state:Stopped') {
        Write-Host "IIS AppPool '$AppPoolName' is already stopped."
        return $false
    }

    Write-Host "Stopping IIS AppPool '$AppPoolName'..."
    $prevPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $appcmd stop apppool /apppool.name:"$AppPoolName" 2>&1 | Out-Null
    }
    finally {
        $ErrorActionPreference = $prevPreference
        $global:LASTEXITCODE = 0
    }

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $prevPreference = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            $stateOutput = (& $appcmd list apppool /name:"$AppPoolName" 2>&1) | Out-String
        }
        finally {
            $ErrorActionPreference = $prevPreference
            $global:LASTEXITCODE = 0
        }
        if ($stateOutput -match 'state:Stopped') {
            Write-Host "IIS AppPool '$AppPoolName' stopped."
            return $true
        }
        Start-Sleep -Seconds 1
    }

    Write-Warning "Timed out waiting for IIS AppPool '$AppPoolName' to reach Stopped state; proceeding with restore."
    return $true
}

function Start-IisAppPoolSafe {
    param([string]$AppPoolName)

    if ([string]::IsNullOrWhiteSpace($AppPoolName)) {
        return
    }

    $appcmd = Join-Path $env:SystemRoot 'system32\inetsrv\appcmd.exe'
    if (-not (Test-Path -LiteralPath $appcmd)) {
        return
    }

    $prevPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        Write-Host "Starting IIS AppPool '$AppPoolName'..."
        & $appcmd start apppool /apppool.name:"$AppPoolName" 2>&1 | Out-Null
    }
    catch {
        Write-Warning "Failed to start IIS AppPool '$AppPoolName': $_"
    }
    finally {
        $ErrorActionPreference = $prevPreference
        $global:LASTEXITCODE = 0
    }
}

Write-Host '============================================================' -ForegroundColor Cyan
Write-Host ' Google Cloud Storage -> PTJournal SQL Server Restore' -ForegroundColor Cyan
Write-Host " Host:        $env:COMPUTERNAME" -ForegroundColor Cyan
Write-Host " Instance:    $SqlInstance" -ForegroundColor Cyan
Write-Host " Database:    $DatabaseName" -ForegroundColor Cyan
Write-Host " Source:      gs://$BucketName/$ObjectName" -ForegroundColor Cyan
Write-Host " Timestamp:   $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')" -ForegroundColor Cyan
Write-Host '============================================================' -ForegroundColor Cyan

# 1. Hard safety guards: NEVER overwrite Primary (exact case-insensitive hostname match)!
if (-not [string]::IsNullOrWhiteSpace($ForbiddenHostName) -and ($env:COMPUTERNAME -ieq $ForbiddenHostName)) {
    throw "SAFETY ABORT: Refusing to restore database on primary host '$env:COMPUTERNAME' (matches forbidden host '$ForbiddenHostName')."
}

if (-not $SkipHostCheck -and -not [string]::IsNullOrWhiteSpace($ExpectedHostName)) {
    if ($env:COMPUTERNAME -ine $ExpectedHostName) {
        throw "Safety guard blocked restore: current host '$env:COMPUTERNAME' does not match expected secondary host '$ExpectedHostName'."
    }
}

# 2. Resolve key file and GcsBackupTool project
$resolvedKeyFile = Resolve-RestoreKeyFile -ExplicitPath $KeyFile
if ([string]::IsNullOrWhiteSpace($ToolProject)) {
    $ToolProject = Join-Path $PSScriptRoot 'GcsBackupTool\GcsBackupTool.csproj'
}
if (-not (Test-Path -LiteralPath $ToolProject)) {
    throw "GcsBackupTool project not found at: $ToolProject"
}

Write-Host "Using GCS reader key: $resolvedKeyFile"

# 3. Prepare restore directory and download backup from GCS
if (-not (Test-Path -LiteralPath $RestoreDirectory)) {
    $null = New-Item -ItemType Directory -Path $RestoreDirectory -Force
}
Grant-SqlServiceFolderAccess -DirectoryPath $RestoreDirectory -InstanceName $SqlInstance -Permission 'R'

$localBackupFile = Join-Path $RestoreDirectory "${DatabaseName}.bak"
$totalTimer = [System.Diagnostics.Stopwatch]::StartNew()

Write-Host "Downloading gs://$BucketName/$ObjectName -> $localBackupFile..."
& dotnet run --project $ToolProject --configuration Release -- `
    download `
    --key-file $resolvedKeyFile `
    --bucket $BucketName `
    --object $ObjectName `
    --file $localBackupFile

if ($LASTEXITCODE -ne 0) {
    throw "GcsBackupTool download failed with exit code $LASTEXITCODE."
}

if (-not (Test-Path -LiteralPath $localBackupFile) -or (Get-Item -LiteralPath $localBackupFile).Length -eq 0) {
    throw "Downloaded backup file is missing or empty: $localBackupFile"
}

$fileSizeMB = [math]::Round(((Get-Item -LiteralPath $localBackupFile).Length / 1MB), 2)
Write-Host "Downloaded backup size: $fileSizeMB MB" -ForegroundColor DarkCyan

$connStr = New-SqlConnectionString -InstanceName $SqlInstance
$escapedDb = $DatabaseName.Replace(']', ']]')
$escapedDbLiteral = $DatabaseName.Replace("'", "''")
$escapedBackupPath = $localBackupFile.Replace("'", "''")

# 4. Verify backup integrity BEFORE stopping IIS or touching the database
Write-Host 'Verifying downloaded backup (RESTORE VERIFYONLY WITH CHECKSUM)...'
Invoke-SqlNonQuery -ConnectionString $connStr -Sql "RESTORE VERIFYONLY FROM DISK = N'$escapedBackupPath' WITH CHECKSUM;" -TimeoutSeconds 0

# 5. Inspect logical files and instance default data/log directories
$logicalFiles = @()
$defaultDataPath = 'C:\Program Files\Microsoft SQL Server\MSSQL16.SQL2022\MSSQL\DATA\'
$defaultLogPath  = 'C:\Program Files\Microsoft SQL Server\MSSQL16.SQL2022\MSSQL\DATA\'

$inspectConn = New-Object System.Data.SqlClient.SqlConnection($connStr)
try {
    $inspectConn.Open()

    $fileListCmd = New-Object System.Data.SqlClient.SqlCommand("RESTORE FILELISTONLY FROM DISK = N'$escapedBackupPath';", $inspectConn)
    $fileListCmd.CommandTimeout = 60
    $reader = $fileListCmd.ExecuteReader()
    try {
        while ($reader.Read()) {
            $logicalFiles += [PSCustomObject]@{
                LogicalName  = $reader['LogicalName'].ToString()
                PhysicalName = $reader['PhysicalName'].ToString()
                Type         = $reader['Type'].ToString()
            }
        }
    }
    finally {
        $reader.Close()
    }

    $pathCmd = New-Object System.Data.SqlClient.SqlCommand(
        "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(512)) AS DataPath, CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS NVARCHAR(512)) AS LogPath;",
        $inspectConn)
    $pathReader = $pathCmd.ExecuteReader()
    try {
        if ($pathReader.Read()) {
            if (-not [string]::IsNullOrWhiteSpace($pathReader['DataPath'].ToString())) {
                $defaultDataPath = $pathReader['DataPath'].ToString()
            }
            if (-not [string]::IsNullOrWhiteSpace($pathReader['LogPath'].ToString())) {
                $defaultLogPath = $pathReader['LogPath'].ToString()
            }
        }
    }
    finally {
        $pathReader.Close()
    }
}
finally {
    $inspectConn.Close()
    $inspectConn.Dispose()
}

$usedPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$moveClauses = @()
$fileIndex = 0

foreach ($lf in $logicalFiles) {
    $fileIndex++
    $ext = [System.IO.Path]::GetExtension($lf.PhysicalName)
    if ([string]::IsNullOrWhiteSpace($ext)) {
        if ($lf.Type -eq 'L') { $ext = '.ldf' } else { $ext = '.mdf' }
    }

    $targetDir = if ($lf.Type -eq 'L') { $defaultLogPath } else { $defaultDataPath }
    $baseFileName = if ($lf.LogicalName.StartsWith($DatabaseName, [System.StringComparison]::OrdinalIgnoreCase)) {
        $lf.LogicalName
    }
    else {
        "${DatabaseName}_$($lf.LogicalName)"
    }

    $candidatePath = Join-Path $targetDir "$baseFileName$ext"
    if (-not $usedPaths.Add($candidatePath)) {
        $candidatePath = Join-Path $targetDir "${baseFileName}_${fileIndex}$ext"
        $null = $usedPaths.Add($candidatePath)
    }

    $escapedLogical = $lf.LogicalName.Replace("'", "''")
    $escapedPhysical = $candidatePath.Replace("'", "''")
    $moveClauses += "MOVE N'$escapedLogical' TO N'$escapedPhysical'"
}

$moveSql = if ($moveClauses.Count -gt 0) { ",`n     " + ($moveClauses -join ",`n     ") } else { '' }

# 6. Stop IIS AppPool, perform restore, remap IIS AppPool SQL user, and always restart AppPool
$stoppedAppPool = $false
$setSingleUser = $false

try {
    $stoppedAppPool = Stop-IisAppPoolIfRunning -AppPoolName $IisAppPoolName

    $restoreConn = New-Object System.Data.SqlClient.SqlConnection($connStr)
    try {
        $restoreConn.Open()

        $checkCmd = New-Object System.Data.SqlClient.SqlCommand("SELECT database_id FROM sys.databases WHERE name = N'$escapedDbLiteral';", $restoreConn)
        $dbExists = $checkCmd.ExecuteScalar()
        if ($null -ne $dbExists -and $dbExists -ne [DBNull]::Value) {
            Write-Host "Setting [$DatabaseName] to SINGLE_USER WITH ROLLBACK IMMEDIATE..."
            $suCmd = New-Object System.Data.SqlClient.SqlCommand("ALTER DATABASE [$escapedDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;", $restoreConn)
            $suCmd.CommandTimeout = 60
            $null = $suCmd.ExecuteNonQuery()
            $setSingleUser = $true
        }

        Write-Host "Restoring [$DatabaseName] from '$localBackupFile'..."
        $restoreSql = @"
RESTORE DATABASE [$escapedDb]
FROM DISK = N'$escapedBackupPath'
WITH REPLACE,
     RECOVERY,
     STATS = 20$moveSql;
"@
        $restoreCmd = New-Object System.Data.SqlClient.SqlCommand($restoreSql, $restoreConn)
        $restoreCmd.CommandTimeout = 0
        $null = $restoreCmd.ExecuteNonQuery()

        Write-Host "Setting [$DatabaseName] back to MULTI_USER..."
        $muCmd = New-Object System.Data.SqlClient.SqlCommand("ALTER DATABASE [$escapedDb] SET MULTI_USER;", $restoreConn)
        $muCmd.CommandTimeout = 60
        $null = $muCmd.ExecuteNonQuery()
        $setSingleUser = $false
    }
    finally {
        $restoreConn.Close()
        $restoreConn.Dispose()
    }

    # Critical for cross-server Windows restore: remap [IIS APPPOOL\PTJournal] to this machine's SID
    if (-not [string]::IsNullOrWhiteSpace($IisLoginName)) {
        Write-Host "Remapping SQL user [$IisLoginName] to local Windows login SID..."
        $escapedLogin = $IisLoginName.Replace(']', ']]')
        $escapedLoginLiteral = $IisLoginName.Replace("'", "''")
        $remapSql = @"
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'$escapedLoginLiteral')
BEGIN
    CREATE LOGIN [$escapedLogin] FROM WINDOWS WITH DEFAULT_DATABASE = [$escapedDb];
END;

USE [$escapedDb];

DECLARE @ownedSchema SYSNAME;
DECLARE @ownedRole SYSNAME;
DECLARE @transferSql NVARCHAR(MAX);

-- Transfer ownership of any schemas owned by the old principal (e.g. db_owner) to [dbo] before dropping the user
DECLARE schema_cursor CURSOR LOCAL FAST_FORWARD FOR
    SELECT s.name
    FROM sys.schemas s
    INNER JOIN sys.database_principals dp ON s.principal_id = dp.principal_id
    WHERE dp.name = N'$escapedLoginLiteral';

OPEN schema_cursor;
FETCH NEXT FROM schema_cursor INTO @ownedSchema;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @transferSql = N'ALTER AUTHORIZATION ON SCHEMA::' + QUOTENAME(@ownedSchema) + N' TO [dbo];';
    EXEC sp_executesql @transferSql;
    FETCH NEXT FROM schema_cursor INTO @ownedSchema;
END;
CLOSE schema_cursor;
DEALLOCATE schema_cursor;

-- Transfer ownership of any custom roles owned by the old principal to [dbo]
DECLARE role_cursor CURSOR LOCAL FAST_FORWARD FOR
    SELECT r.name
    FROM sys.database_principals r
    INNER JOIN sys.database_principals o ON r.owning_principal_id = o.principal_id
    WHERE r.type = 'R' AND r.is_fixed_role = 0 AND o.name = N'$escapedLoginLiteral';

OPEN role_cursor;
FETCH NEXT FROM role_cursor INTO @ownedRole;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @transferSql = N'ALTER AUTHORIZATION ON ROLE::' + QUOTENAME(@ownedRole) + N' TO [dbo];';
    EXEC sp_executesql @transferSql;
    FETCH NEXT FROM role_cursor INTO @ownedRole;
END;
CLOSE role_cursor;
DEALLOCATE role_cursor;

IF EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$escapedLoginLiteral')
BEGIN
    DROP USER [$escapedLogin];
END;

CREATE USER [$escapedLogin] FOR LOGIN [$escapedLogin];
ALTER ROLE [db_owner] ADD MEMBER [$escapedLogin];
"@
        Invoke-SqlNonQuery -ConnectionString $connStr -Sql $remapSql -TimeoutSeconds 60
    }

    # Verify restored data directly in SQL Server
    $journalCount = Invoke-SqlScalar -ConnectionString $connStr -Sql "SELECT COUNT(*) FROM [$escapedDb].[j].[Journal];"
    $pageCount    = Invoke-SqlScalar -ConnectionString $connStr -Sql "SELECT COUNT(*) FROM [$escapedDb].[j].[Page];"
    Write-Host "Restored DB stats: Journals=$journalCount, Pages=$pageCount" -ForegroundColor Green
}
catch {
    if ($setSingleUser) {
        Write-Warning "Restore failed while database was in SINGLE_USER mode; attempting to return [$DatabaseName] to MULTI_USER..."
        try {
            Invoke-SqlNonQuery -ConnectionString $connStr -Sql "ALTER DATABASE [$escapedDb] SET MULTI_USER;" -TimeoutSeconds 30
        }
        catch {
            Write-Warning "Could not reset [$DatabaseName] to MULTI_USER: $_"
        }
    }
    throw
}
finally {
    if ($stoppedAppPool) {
        Start-IisAppPoolSafe -AppPoolName $IisAppPoolName
    }
}

# 7. End-to-end smoke check via IIS (verifies IIS AppPool -> SQL Server login works!)
if (-not [string]::IsNullOrWhiteSpace($SmokeCheckUrl)) {
    Write-Host "Running API smoke check: GET $SmokeCheckUrl..."
    $smokeOk = $false
    $lastSmokeError = $null

    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            $serverName = Invoke-RestMethod -Uri $SmokeCheckUrl -Method Get -TimeoutSec 15 -UseBasicParsing
            Write-Host "API smoke check OK (attempt $attempt): Debug/ServerName -> '$serverName'" -ForegroundColor Green
            $smokeOk = $true
            break
        }
        catch {
            $lastSmokeError = $_
            Write-Host "Smoke check attempt $attempt failed; waiting 3s before retry..." -ForegroundColor Yellow
            Start-Sleep -Seconds 3
        }
    }

    if (-not $smokeOk) {
        throw "API smoke check failed at '$SmokeCheckUrl' after restore: $lastSmokeError"
    }
}

$totalTimer.Stop()
Write-Host "Restore completed successfully in $([math]::Round($totalTimer.Elapsed.TotalSeconds, 2))s." -ForegroundColor Green
