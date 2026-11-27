-- 1. Add GetTask3 default inbox columns to [j].[Journal] (distinct from Journal's own [InboxName])
IF COL_LENGTH('[j].[Journal]', 'GetTaskInboxElementId') IS NULL
BEGIN
    ALTER TABLE [j].[Journal] ADD [GetTaskInboxElementId] INT NULL;
END;
GO

IF COL_LENGTH('[j].[Journal]', 'GetTaskInboxName') IS NULL
BEGIN
    ALTER TABLE [j].[Journal] ADD [GetTaskInboxName] NVARCHAR(255) NULL;
END;
GO

-- 2. Rebuild covering index on [j].[Journal] to include GetTask inbox columns
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Journal_ParentId_Deleted_Archived_Covering' AND object_id = OBJECT_ID('[j].[Journal]'))
BEGIN
    DROP INDEX IX_Journal_ParentId_Deleted_Archived_Covering ON [j].[Journal];
END;
GO

CREATE NONCLUSTERED INDEX IX_Journal_ParentId_Deleted_Archived_Covering
ON [j].[Journal] (ParentId, Deleted, Archived)
INCLUDE (JournalId, Name, PublicHash, InboxName, GetTaskInboxElementId, GetTaskInboxName);
GO

-- 3. Create [j].[PageTaskLink] table for idempotency and Journal <-> GetTask3 task links
IF OBJECT_ID('[j].[PageTaskLink]', 'U') IS NULL
BEGIN
    CREATE TABLE [j].[PageTaskLink]
    (
        [PageTaskLinkId] INT IDENTITY(1,1) NOT NULL,
        [ClientTaskId] UNIQUEIDENTIFIER NOT NULL,
        [PageId] INT NOT NULL,
        [JournalId] INT NOT NULL,
        [GetTaskElementId] INT NOT NULL,
        [GetTaskInboxElementId] INT NOT NULL,
        [GetTaskInboxName] NVARCHAR(255) NULL,
        [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_PageTaskLink_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_PageTaskLink] PRIMARY KEY CLUSTERED ([PageTaskLinkId]),
        CONSTRAINT [UQ_PageTaskLink_ClientTaskId] UNIQUE NONCLUSTERED ([ClientTaskId]),
        CONSTRAINT [FK_PageTaskLink_Page] FOREIGN KEY ([PageId]) REFERENCES [j].[Page]([PageId]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PageTaskLink_PageId' AND object_id = OBJECT_ID('[j].[PageTaskLink]'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_PageTaskLink_PageId
    ON [j].[PageTaskLink] ([PageId]);
END;
GO
