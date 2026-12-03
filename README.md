# ProductivityTools.Journal.Api xx
Group of application which helps to write notes from meetings  

[Column Descriptions](docs/ColumnDescription.MD)

## Setup 

[Environment]::SetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS","C:\Bin\GitHub\Home.Configuration\ptjournal-serviceaccount.json")

## User validation-

In each method which returns information to database application made additionall call which validates if user is owner of the particular tree in which journal item exists. If user owns the parent tree the condition is also meet.  x

**jl.VerifyOwnership**

SQL function takes paramters
- email
- TreeIds - it is a list of TreeIds for which journalItems should be returned

In function validation creates copy of the TreeIds table and iterate through it (deleting records after processing).

Foreach record it perform select which validates if particular TreeId or any of the parent of this TreeId (GetTreePath) is added to the TreeOwner table.

```SQL
CREATE FUNCTION jl.VerifyOwnership (@email VARCHAR(100),@TreeIds [jl].[TreeArray] READONLY)
RETURNS BIT
AS
BEGIN
	DECLARE @TreeIdsTemp [jl].[TreeArray]
	INSERT @TreeIdsTemp(TreeId)
	SELECT TreeId from @TreeIds

	DECLARE @TreeId INT
	DECLARE @recordCount INT
	WHILE exists (Select * From @TreeIdsTemp)
	BEGIN

		SELECT @TreeId = MIN(TreeId) from @TreeIdsTemp
		DELETE from @TreeIdsTemp Where TreeID = @TreeId

		select @recordCount=COUNT(1) from [jl].Tree T
		inner join [jl].TreeOwners [TO] on T.TreeId=[TO].TreeId
		inner join [jl].[User] [U] ON U.UserId=[TO].UserId
		inner join [jl].GetTreePath(@TreeId) TP ON TP.TreeId=T.TreeId
		WHERE U.email=@email

		IF (@recordCount=0) RETURN 0
	END
	RETURN 1
END;
GO
```

In function custom type is used

```SQL
CREATE TYPE [jl].TreeArray AS TABLE(TreeId INT NOT NULL)
```

**GetTreePath**

Function for given TreeId returns all parents until root node.
```SQL
CREATE FUNCTION [jl].GetTreePath (@TreeId INT)
RETURNS @TreePath TABLE (TreeId INT)
AS
BEGIN
	DECLARE @ParentId INT
	SELECT @TreeId=[TreeId], @ParentId=ParentId FROM [jl].[Tree] WHERE TreeId=@TreeId	

	WHILE (@TreeId!=@ParentId)
	BEGIN
		INSERT @TreePath(TreeId) VALUES(@TreeId)
		SELECT @TreeId=[TreeId], @ParentId=ParentID FROM [jl].[Tree] WHERE TreeId=@ParentId
	END
	INSERT @TreePath(TreeId) VALUES(@TreeId)
	RETURN;
END
```

## Running on Prod

Application needs google credentials service account to run.
The GOOGLE_APPLICATION_CREDENTIALS varable is set in the gighub actions file. The variable points to: C:\Bin\GitHub\Home.Configuration\ptjournal-serviceaccount.json

In Windows, services like IIS (and its worker processes) inherit their environment variables from the Service Control Manager (SCM). The SCM only loads machine environment variables at system boot. Therefore, setting a machine-wide variable will not take effect for IIS unless the computer is restarted.
The github action has a step that configures the environment variable directly on the IIS Application Pool (PTJournal) using appcmd.exe.

## Database Backup & Secondary Server Restore

The `PTJournal` SQL Server database (`.\SQL2022`) is backed up daily from the **Primary server (`2026-02-M900`)** to Google Cloud Storage (`gs://pwujczyk-pt-db-backup/ptjournal.bak`) and automatically restored onto the **Secondary server (`2024-12-M710Q`)** via GitHub Actions ([.github/workflows/backup-and-sync-db.yml](.github/workflows/backup-and-sync-db.yml)).

Object Versioning on `gs://pwujczyk-pt-db-backup` keeps historical daily versions automatically whenever `ptjournal.bak` is updated.

### Automated Daily Schedule (GitHub Actions)

1. Runs daily at **`02:00 UTC`** (`03:00` CET / `04:00` CEST), or on demand via **Actions → Backup and Sync Database → Run workflow** with mode `both`, `backup-only`, or `restore-only`.
2. **`resolve-runners`** (`ubuntu-latest`): finds online self-hosted runners matching `2026-02-M900` (Primary) and `2024-12-M710Q` (Secondary).
3. **`backup-primary`** (`2026-02-M900`): runs [deployment/Backup-DatabaseToGcs.ps1](deployment/Backup-DatabaseToGcs.ps1).
4. **`restore-secondary`** (`2024-12-M710Q`): runs [deployment/Restore-DatabaseFromGcs.ps1](deployment/Restore-DatabaseFromGcs.ps1) only after `backup-primary` succeeds.

### Backup Procedure (`2026-02-M900`)

1. Verifies the current machine hostname matches `2026-02-M900`.
2. Creates a `COPY_ONLY`, `COMPRESSION`, `CHECKSUM` backup to `C:\Bin\db-backup\PTJournal\PTJournal.staging.bak`.
3. Verifies backup integrity with `RESTORE VERIFYONLY WITH CHECKSUM` and promotes it to `PTJournal.bak`.
4. Uploads `PTJournal.bak` to `gs://pwujczyk-pt-db-backup/ptjournal.bak` using the `.NET 9` helper [deployment/GcsBackupTool/Program.cs](deployment/GcsBackupTool/Program.cs) and writer key (`GCS_BACKUP_WRITER_KEY` secret or `C:\Bin\GitHub\Home.Configuration\PT-pwujczyk-pt-db-backup-writer.json`).

Manual run on `2026-02-M900`:
```powershell
.\deployment\Backup-DatabaseToGcs.ps1
```

### Restore Procedure (`2024-12-M710Q`)

1. Enforces host safety guards: refuses to run on `2026-02-M900` and requires `2024-12-M710Q`.
2. Downloads `gs://pwujczyk-pt-db-backup/ptjournal.bak` atomically (via `.part` + byte-size verification) using reader key (`GCS_BACKUP_READER_KEY` secret or `C:\Bin\GitHub\Home.Configuration\PT-pwujczyk-pt-db-backup-reader.json`).
3. Verifies the downloaded file with `RESTORE VERIFYONLY WITH CHECKSUM` before stopping IIS or modifying the database.
4. Stops IIS AppPool `PTJournal`, puts `PTJournal` into `SINGLE_USER WITH ROLLBACK IMMEDIATE`, executes `RESTORE DATABASE ... WITH REPLACE, RECOVERY, MOVE ...`, and returns the database to `MULTI_USER` within a single SQL session.
5. Drops and recreates database user `[IIS APPPOOL\PTJournal]` mapped to the local server's Windows login SID and adds it to `db_owner` (required because Windows AppPool SIDs differ across servers).
6. Always restarts IIS AppPool `PTJournal` in `finally` and verifies end-to-end DB connectivity via `GET http://localhost:8008/api/Debug/ServerName`.

Manual run on `2024-12-M710Q`:
```powershell
.\deployment\Restore-DatabaseFromGcs.ps1
```

Disaster-recovery restore directly onto Primary (`2026-02-M900`, only when intentionally recovering Primary):
```powershell
.\deployment\Restore-DatabaseFromGcs.ps1 -ForbiddenHostName '' -SkipHostCheck
```

### Switching Primary / Secondary & GCP Key Setup

See [deployment/README.md](deployment/README.md) for the exact `gcloud` commands to create `pwujczyk-pt-db-backup-writer` and instructions for switching `PRIMARY_HOST` / `SECONDARY_HOST` if roles ever change.
