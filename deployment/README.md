# PTJournal Daily Cloud Backup & Secondary Sync

Automated daily backup of SQL Server database `PTJournal` from **Primary (`2026-02-M900`)** to Google Cloud Storage (`gs://pwujczyk-pt-db-backup/ptjournal.bak`) and daily restore onto **Secondary (`2024-12-M710Q`)**, orchestrated by GitHub Actions ([backup-and-sync-db.yml](../.github/workflows/backup-and-sync-db.yml)).

## Flow

1. **Schedule**: Daily at `02:00 UTC` (`03:00 CET` / `04:00 CEST`), or manually via **Actions → Backup and Sync Database → Run workflow** (`both`, `backup-only`, `restore-only`).
2. **`resolve-runners`** (`ubuntu-latest`): Finds online self-hosted runners matching `2026-02-M900` (Primary) and `2024-12-M710Q` (Secondary).
3. **`backup-primary`** (`2026-02-M900`):
   - Runs [Backup-DatabaseToGcs.ps1](Backup-DatabaseToGcs.ps1).
   - Creates a `COPY_ONLY`, `COMPRESSION`, `CHECKSUM` backup on `.\SQL2022`.
   - Verifies integrity with `RESTORE VERIFYONLY WITH CHECKSUM`.
   - Uploads to `gs://pwujczyk-pt-db-backup/ptjournal.bak` via [GcsBackupTool](GcsBackupTool/Program.cs) (`.NET 9` + `Google.Cloud.Storage.V1`).
4. **`restore-secondary`** (`2024-12-M710Q`, runs only after `backup-primary` succeeds):
   - Runs [Restore-DatabaseFromGcs.ps1](Restore-DatabaseFromGcs.ps1) with a hard guard refusing execution on `2026-02-M900`.
   - Atomically downloads `ptjournal.bak` and runs `RESTORE VERIFYONLY WITH CHECKSUM` before touching IIS or the live DB.
   - Stops IIS AppPool `PTJournal`, sets `SINGLE_USER WITH ROLLBACK IMMEDIATE`, runs `RESTORE DATABASE ... WITH REPLACE, RECOVERY, MOVE ...`, restores `MULTI_USER`, and remaps `[IIS APPPOOL\PTJournal]` to the local Windows SID (`db_owner`).
   - Always restarts IIS AppPool `PTJournal` (`finally`) and runs an end-to-end smoke check against `GET http://localhost:8008/api/Debug/ServerName`.

## One-Time GCP Setup (Writer Service Account)

The **reader** key (`PT-pwujczyk-pt-db-backup-reader.json`) is already in `Home.Configuration` and works out of the box on `2024-12-M710Q`.

For **uploading from `2026-02-M900`**, create a dedicated writer service account scoped only to `ptjournal*` objects in `gs://pwujczyk-pt-db-backup`:

```bash
# 1. Create the writer service account in project ptprojectsweb
gcloud iam service-accounts create pwujczyk-pt-db-backup-writer \
  --project=ptprojectsweb \
  --display-name="PT DB Backup Writer (PTJournal)"

# 2. Grant objectUser scoped ONLY to ptjournal* objects inside pwujczyk-pt-db-backup
gcloud storage buckets add-iam-policy-binding gs://pwujczyk-pt-db-backup \
  --member="serviceAccount:pwujczyk-pt-db-backup-writer@ptprojectsweb.iam.gserviceaccount.com" \
  --role="roles/storage.objectUser" \
  --condition="expression=resource.name.startsWith('projects/_/buckets/pwujczyk-pt-db-backup/objects/ptjournal'),title=ptjournal-backup-writer,description=Allows uploading and overwriting only ptjournal backup objects"

# 3. Verify Object Versioning is enabled (preserves daily history automatically)
gcloud storage buckets describe gs://pwujczyk-pt-db-backup --format="value(versioning)"
# If not enabled:
# gcloud storage buckets update gs://pwujczyk-pt-db-backup --versioning

# 4. Generate JSON key
gcloud iam service-accounts keys create PT-pwujczyk-pt-db-backup-writer.json \
  --iam-account=pwujczyk-pt-db-backup-writer@ptprojectsweb.iam.gserviceaccount.com
```

Then provide the writer key in **either** of these two ways:
- **Option 1 (matches existing `Home.Configuration` convention):** Add `PT-pwujczyk-pt-db-backup-writer.json` to `Home.Configuration` and push — it syncs automatically to `C:\Bin\GitHub\Home.Configuration\PT-pwujczyk-pt-db-backup-writer.json` on `2026-02-M900`.
- **Option 2 (GitHub Actions Secret):** Paste the JSON contents into repository secret `GCS_BACKUP_WRITER_KEY` (and optionally `GCS_BACKUP_READER_KEY` for `2024-12-M710Q`).

## Switching Primary / Secondary Later

If you ever promote `2024-12-M710Q` to Primary (and point `journal-api` DNS there), update `PRIMARY_HOST` and `SECONDARY_HOST` at the top of [.github/workflows/backup-and-sync-db.yml](../.github/workflows/backup-and-sync-db.yml) **before** the next scheduled run so the new Primary is never overwritten.
