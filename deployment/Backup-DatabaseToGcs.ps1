<#
.SYNOPSIS
    Creates a verified, compressed SQL Server backup of PTJournal and uploads it to Google Cloud Storage.

.DESCRIPTION
    Intended to run ONLY on the Primary Windows server (2026-02-M900).
    1. Verifies the current machine matches ExpectedHostName exactly (safety guard).
    2. Creates a COPY_ONLY compressed backup with CHECKSUM to a local staging file.
    3. Verifies backup integrity via RESTORE VERIFYONLY WITH CHECKSUM.
    4. Promotes the verified staging file to the stable local backup path.
    5. Uploads the backup to Google Cloud Storage using deployment/GcsBackupTool (.NET 9).
#>

[CmdletBinding()]
param(
    [string]$DatabaseName = 'PTJournal',
    [string]$SqlInstance = '.\SQL2022',
    [string]$BackupDirectory = 'C:\Bin\db-backup\PTJournal',
    [string]$BucketName = 'pwujczyk-pt-db-backup',
    [string]$ObjectName = 'ptjournal.bak',
    [string]$KeyFile = '',
    [string]$ToolProject = '',
    [string]$ExpectedHostName = '2026-02-M900',
    [switch]$SkipHostCheck
)

$ErrorActionPreference = 'Stop'

function Resolve-BackupKeyFile {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitPath)) {
            throw "Specified GCS writer key file does not exist: $ExplicitPath"
        }
        return (Resolve-Path -LiteralPath $ExplicitPath).Path
    }

    if (-not [string]::IsNullOrWhiteSpace($env:GCS_BACKUP_WRITER_KEY_FILE) -and (Test-Path -LiteralPath $env:GCS_BACKUP_WRITER_KEY_FILE)) {
        return (Resolve-Path -LiteralPath $env:GCS_BACKUP_WRITER_KEY_FILE).Path
    }

    $candidates = @(
        'C:\Bin\GitHub\Home.Configuration\PT-pwujczyk-pt-db-backup-writer.json'
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    throw ("Could not find GCS writer service account key. Configure GitHub secret " +
        "'GCS_BACKUP_WRITER_KEY' or place 'PT-pwujczyk-pt-db-backup-writer.json' in " +
        "'C:\Bin\GitHub\Home.Configuration\'.")
}

function Grant-SqlServiceFolderAccess {
    param(
        [string]$DirectoryPath,
        [string]$InstanceName,
        [string]$Permission = 'M'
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

Write-Host '============================================================' -ForegroundColor Cyan
Write-Host ' PTJournal SQL Server Backup -> Google Cloud Storage' -ForegroundColor Cyan
Write-Host " Host:        $env:COMPUTERNAME" -ForegroundColor Cyan
Write-Host " Instance:    $SqlInstance" -ForegroundColor Cyan
Write-Host " Database:    $DatabaseName" -ForegroundColor Cyan
Write-Host " Destination: gs://$BucketName/$ObjectName" -ForegroundColor Cyan
Write-Host " Timestamp:   $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')" -ForegroundColor Cyan
Write-Host '============================================================' -ForegroundColor Cyan

# 1. Host safety guard (exact case-insensitive hostname match)
if (-not $SkipHostCheck -and -not [string]::IsNullOrWhiteSpace($ExpectedHostName)) {
    if ($env:COMPUTERNAME -ine $ExpectedHostName) {
        throw "Safety guard blocked backup: current host '$env:COMPUTERNAME' does not match expected primary host '$ExpectedHostName'."
    }
}

# 2. Resolve key file and GcsBackupTool project
$resolvedKeyFile = Resolve-BackupKeyFile -ExplicitPath $KeyFile
if ([string]::IsNullOrWhiteSpace($ToolProject)) {
    $ToolProject = Join-Path $PSScriptRoot 'GcsBackupTool\GcsBackupTool.csproj'
}
if (-not (Test-Path -LiteralPath $ToolProject)) {
    throw "GcsBackupTool project not found at: $ToolProject"
}

Write-Host "Using GCS writer key: $resolvedKeyFile"

# 3. Prepare backup directory
if (-not (Test-Path -LiteralPath $BackupDirectory)) {
    $null = New-Item -ItemType Directory -Path $BackupDirectory -Force
}
Grant-SqlServiceFolderAccess -DirectoryPath $BackupDirectory -InstanceName $SqlInstance -Permission 'M'

$stagingFile = Join-Path $BackupDirectory "${DatabaseName}.staging.bak"
$finalFile   = Join-Path $BackupDirectory "${DatabaseName}.bak"

if (Test-Path -LiteralPath $stagingFile) {
    Remove-Item -LiteralPath $stagingFile -Force
}

$connStr = New-SqlConnectionString -InstanceName $SqlInstance
$escapedDb = $DatabaseName.Replace(']', ']]')
$escapedStagingPath = $stagingFile.Replace("'", "''")

$totalTimer = [System.Diagnostics.Stopwatch]::StartNew()

try {
    # 4. Log source row counts for auditability
    try {
        $journalCount = Invoke-SqlScalar -ConnectionString $connStr -Sql "SELECT COUNT(*) FROM [$escapedDb].[j].[Journal];"
        $pageCount    = Invoke-SqlScalar -ConnectionString $connStr -Sql "SELECT COUNT(*) FROM [$escapedDb].[j].[Page];"
        Write-Host "Source DB stats: Journals=$journalCount, Pages=$pageCount" -ForegroundColor DarkCyan
    }
    catch {
        Write-Warning "Could not query source DB row counts (continuing backup): $_"
    }

    # 5. Create compressed, checksummed COPY_ONLY backup
    Write-Host "Creating SQL Server backup -> $stagingFile..."
    $backupSql = @"
BACKUP DATABASE [$escapedDb]
TO DISK = N'$escapedStagingPath'
WITH FORMAT,
     INIT,
     COPY_ONLY,
     COMPRESSION,
     CHECKSUM,
     NAME = N'$escapedDb - Daily Cloud Backup',
     STATS = 20;
"@
    Invoke-SqlNonQuery -ConnectionString $connStr -Sql $backupSql -TimeoutSeconds 0

    if (-not (Test-Path -LiteralPath $stagingFile) -or (Get-Item -LiteralPath $stagingFile).Length -eq 0) {
        throw "Backup file was not created or is empty: $stagingFile"
    }

    # 6. Verify backup integrity before uploading
    Write-Host 'Verifying backup integrity (RESTORE VERIFYONLY WITH CHECKSUM)...'
    $verifySql = "RESTORE VERIFYONLY FROM DISK = N'$escapedStagingPath' WITH CHECKSUM;"
    Invoke-SqlNonQuery -ConnectionString $connStr -Sql $verifySql -TimeoutSeconds 0

    # Promote verified staging file to stable local path
    Move-Item -LiteralPath $stagingFile -Destination $finalFile -Force

    $fileSizeMB = [math]::Round(((Get-Item -LiteralPath $finalFile).Length / 1MB), 2)
    Write-Host "Verified backup ready: $finalFile ($fileSizeMB MB)" -ForegroundColor Green

    # 7. Upload to Google Cloud Storage
    Write-Host "Uploading backup to gs://$BucketName/$ObjectName..."
    & dotnet run --project $ToolProject --configuration Release -- `
        upload `
        --key-file $resolvedKeyFile `
        --bucket $BucketName `
        --object $ObjectName `
        --file $finalFile

    if ($LASTEXITCODE -ne 0) {
        throw "GcsBackupTool upload failed with exit code $LASTEXITCODE."
    }

    $totalTimer.Stop()
    Write-Host "Backup and upload completed successfully in $([math]::Round($totalTimer.Elapsed.TotalSeconds, 2))s." -ForegroundColor Green
}
catch {
    if (Test-Path -LiteralPath $stagingFile) {
        Remove-Item -LiteralPath $stagingFile -Force -ErrorAction SilentlyContinue
    }
    throw
}
