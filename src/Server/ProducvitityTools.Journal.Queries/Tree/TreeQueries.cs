using Microsoft.EntityFrameworkCore;
using ProductivityTools.Journal.Database;
using ProductivityTools.Meetings.Database;
using ProductivityTools.Meetings.Database.Objects;
using ProducvitityTools.Journal.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ProducvitityTools.Meetings.Queries
{
    public interface ITreeQueries
    {
        ProductivityTools.Meetings.Database.Objects.Journal GetRoot();
        List<ProductivityTools.Meetings.Database.Objects.Journal> GetTree(string email, int parentId, bool includeArchived = false);
        List<ProductivityTools.Meetings.Database.Objects.Journal> GetUserJournals(string email, bool includeArchived = false);
        List<ProductivityTools.Meetings.Database.Objects.Journal> GetJournalAncestors(int journalId);
        ProductivityTools.Meetings.Database.Objects.Journal GetTreeNode(int id);
        bool ValidateOnershipCall(string email, int[] treeIds);
        ProductivityTools.Meetings.Database.Objects.Journal GetJournalByPublicHash(string publicHash);
        List<ProductivityTools.Meetings.Database.Objects.Journal> GetChildJournals(int parentId, bool includeArchived = false);
        string GetJournalPath(int journalId);
        Dictionary<int, string> GetJournalPaths(IEnumerable<int> journalIds);
        List<int> GetFlatChildsIdPublic(int parentId, bool includeArchived = false);
    }

    class TreeQueries : ITreeQueries
    {
        MeetingContext MeetingContext;
        private static ProductivityTools.Meetings.Database.Objects.Journal _cachedRoot;

        public TreeQueries(MeetingContext context)
        {
            this.MeetingContext = context;
        }

        internal static ProductivityTools.Meetings.Database.Objects.Journal GetRoot(MeetingContext context)
        {
            if (_cachedRoot == null)
            {
                _cachedRoot = context.Journal
                    .AsNoTracking()
                    .First(x => x.Name == "Root");
            }
            return _cachedRoot;
        }

        public ProductivityTools.Meetings.Database.Objects.Journal GetRoot()
        {
            return GetRoot(this.MeetingContext);
        }

        public List<ProductivityTools.Meetings.Database.Objects.Journal> GetTree(string email, int parentId, bool includeArchived = false)
        {
            var result = this.MeetingContext.Journal.Where(x => x.ParentId == parentId && x.JournalId != x.ParentId && x.Deleted == false && (includeArchived || x.Archived == false)).ToList();
            return result;
        }

        public List<ProductivityTools.Meetings.Database.Objects.Journal> GetUserJournals(string email, bool includeArchived = false)
        {
            var sql = includeArchived
                ? @"
                WITH UserTree AS (
                    SELECT j.JournalId, j.ParentId, j.Name, j.Deleted, j.PublicHash, j.InboxName, j.Archived, j.GetTaskInboxElementId, j.GetTaskInboxName
                    FROM [j].[Journal] j
                    INNER JOIN [j].[JournalOwner] jo ON j.JournalId = jo.JournalId
                    INNER JOIN [j].[User] u ON jo.UserId = u.UserId
                    WHERE u.email = {0} AND j.Deleted = 0
                    UNION ALL
                    SELECT child.JournalId, child.ParentId, child.Name, child.Deleted, child.PublicHash, child.InboxName, child.Archived, child.GetTaskInboxElementId, child.GetTaskInboxName
                    FROM [j].[Journal] child
                    INNER JOIN UserTree parent ON child.ParentId = parent.JournalId
                    WHERE child.JournalId != child.ParentId AND child.Deleted = 0
                )
                SELECT DISTINCT JournalId, ParentId, Name, Deleted, PublicHash, InboxName, Archived, GetTaskInboxElementId, GetTaskInboxName FROM UserTree;"
                : @"
                WITH UserTree AS (
                    SELECT j.JournalId, j.ParentId, j.Name, j.Deleted, j.PublicHash, j.InboxName, j.Archived, j.GetTaskInboxElementId, j.GetTaskInboxName
                    FROM [j].[Journal] j
                    INNER JOIN [j].[JournalOwner] jo ON j.JournalId = jo.JournalId
                    INNER JOIN [j].[User] u ON jo.UserId = u.UserId
                    WHERE u.email = {0} AND j.Deleted = 0 AND j.Archived = 0
                    UNION ALL
                    SELECT child.JournalId, child.ParentId, child.Name, child.Deleted, child.PublicHash, child.InboxName, child.Archived, child.GetTaskInboxElementId, child.GetTaskInboxName
                    FROM [j].[Journal] child
                    INNER JOIN UserTree parent ON child.ParentId = parent.JournalId
                    WHERE child.JournalId != child.ParentId AND child.Deleted = 0 AND child.Archived = 0
                )
                SELECT DISTINCT JournalId, ParentId, Name, Deleted, PublicHash, InboxName, Archived, GetTaskInboxElementId, GetTaskInboxName FROM UserTree;";

            var result = this.MeetingContext.Journal
                .FromSqlRaw(sql, email)
                .AsNoTracking()
                .ToList();

            return result;
        }

        public List<ProductivityTools.Meetings.Database.Objects.Journal> GetJournalAncestors(int journalId)
        {
            var sql = @"
                WITH Ancestors AS (
                    SELECT j.JournalId, j.ParentId, j.Name, j.Deleted, j.PublicHash, j.InboxName, j.Archived, j.GetTaskInboxElementId, j.GetTaskInboxName, 0 AS Depth
                    FROM [j].[Journal] j
                    WHERE j.JournalId = {0} AND j.Deleted = 0 AND j.JournalId != 1 AND j.ParentId IS NOT NULL AND j.Name != 'Root'
                    UNION ALL
                    SELECT parent.JournalId, parent.ParentId, parent.Name, parent.Deleted, parent.PublicHash, parent.InboxName, parent.Archived, parent.GetTaskInboxElementId, parent.GetTaskInboxName, a.Depth + 1 AS Depth
                    FROM [j].[Journal] parent
                    INNER JOIN Ancestors a ON parent.JournalId = a.ParentId
                    WHERE parent.JournalId != a.JournalId AND parent.Deleted = 0 AND parent.JournalId != 1 AND parent.ParentId IS NOT NULL AND parent.Name != 'Root' AND a.Depth < 50
                )
                SELECT JournalId, ParentId, Name, Deleted, PublicHash, InboxName, Archived, GetTaskInboxElementId, GetTaskInboxName
                FROM Ancestors
                ORDER BY Depth ASC;";

            return this.MeetingContext.Journal
                .FromSqlRaw(sql, journalId)
                .AsNoTracking()
                .ToList();
        }

        public ProductivityTools.Meetings.Database.Objects.Journal GetTreeNode(int id)
        {
            var result = this.MeetingContext.Journal.SingleOrDefault(x => x.JournalId == id);
            return result;
        }

        public bool ValidateOnershipCall(string email, int[] treeIds)
        {
            var r = DatabaseHelpers.ExecutVerifyOwnership(this.MeetingContext, email, treeIds);
            return r;
        }

        public ProductivityTools.Meetings.Database.Objects.Journal GetJournalByPublicHash(string publicHash)
        {
            if (string.IsNullOrEmpty(publicHash))
            {
                return null;
            }
            var result = this.MeetingContext.Journal
                .SingleOrDefault(x => x.PublicHash == publicHash && x.Deleted == false);
            return result;
        }

        public List<ProductivityTools.Meetings.Database.Objects.Journal> GetChildJournals(int parentId, bool includeArchived = false)
        {
            var result = this.MeetingContext.Journal
                .Where(x => x.ParentId == parentId && x.JournalId != x.ParentId && x.Deleted == false && (includeArchived || x.Archived == false))
                .ToList();
            return result;
        }

        public string GetJournalPath(int journalId)
        {
            var paths = GetJournalPaths(new[] { journalId });
            return paths.TryGetValue(journalId, out var path) ? path : string.Empty;
        }

        public Dictionary<int, string> GetJournalPaths(IEnumerable<int> journalIds)
        {
            var result = new Dictionary<int, string>();
            var allJournals = this.MeetingContext.Journal
                .AsNoTracking()
                .Where(x => x.Deleted == false)
                .Select(x => new { x.JournalId, x.ParentId, x.Name })
                .ToDictionary(x => x.JournalId);

            foreach (var id in journalIds.Distinct())
            {
                var names = new List<string>();
                int? currentId = id;
                while (currentId.HasValue && allJournals.TryGetValue(currentId.Value, out var current) && current.Name != "Root")
                {
                    names.Add(current.Name);
                    if (!current.ParentId.HasValue || current.ParentId.Value == current.JournalId)
                    {
                        break;
                    }
                    currentId = current.ParentId.Value;
                }
                if (names.Count == 0 && currentId.HasValue && allJournals.TryGetValue(currentId.Value, out var rootNode))
                {
                    names.Add(rootNode.Name);
                }
                names.Reverse();
                result[id] = string.Join(" / ", names);
            }
            return result;
        }

        public List<int> GetFlatChildsIdPublic(int parentId, bool includeArchived = false)
        {
            var sql = includeArchived
                ? @"
                WITH PublicTree AS (
                    SELECT j.JournalId
                    FROM [j].[Journal] j
                    WHERE j.ParentId = {0} AND j.JournalId != j.ParentId AND j.Deleted = 0
                    UNION ALL
                    SELECT child.JournalId
                    FROM [j].[Journal] child
                    INNER JOIN PublicTree parent ON child.ParentId = parent.JournalId
                    WHERE child.JournalId != child.ParentId AND child.Deleted = 0
                )
                SELECT DISTINCT JournalId AS [Value] FROM PublicTree;"
                : @"
                WITH PublicTree AS (
                    SELECT j.JournalId
                    FROM [j].[Journal] j
                    WHERE j.ParentId = {0} AND j.JournalId != j.ParentId AND j.Deleted = 0 AND j.Archived = 0
                    UNION ALL
                    SELECT child.JournalId
                    FROM [j].[Journal] child
                    INNER JOIN PublicTree parent ON child.ParentId = parent.JournalId
                    WHERE child.JournalId != child.ParentId AND child.Deleted = 0 AND child.Archived = 0
                )
                SELECT DISTINCT JournalId AS [Value] FROM PublicTree;";

            var childJournals = this.MeetingContext.Database
                .SqlQueryRaw<int>(sql, parentId)
                .ToList();

            return childJournals;
        }
    }
}