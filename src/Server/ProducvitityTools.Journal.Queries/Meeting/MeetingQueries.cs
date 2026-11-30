using Microsoft.EntityFrameworkCore;
using ProductivityTools.Journal.Database;
using ProductivityTools.Meetings.Database;
using ProductivityTools.Meetings.Database.Objects;
using ProducvitityTools.Journal.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Reflection.Metadata;
using System.Xml.Linq;

namespace ProducvitityTools.Meetings.Queries
{
    public class MeetingQueries : IMeetingQueries
    {
        MeetingContext MeetingContext;

        public MeetingQueries(MeetingContext context)
        {
            this.MeetingContext = context;
        }

        public string GetServerName()
        {
            string server = this.MeetingContext.Database.SqlQuery<string>($"select @@SERVERNAME as value").Single();
            return server;
        }

        public List<Page> GetPages()
        {
            //do not know when it is used, so throw it.
            throw new UnauthorizedAccessException();
            var result = this.MeetingContext.Pages
              //  .Include(x => x.NotesList)
                .ToList();
            return result;
        }

        public List<Page> GetPages(string email, List<int> treeNodeId)
        {
            var root = TreeQueries.GetRoot(this.MeetingContext);
            treeNodeId.RemoveAll(x => x == root.JournalId);
            QueriesHelper.ValidateOnershipCall(this.MeetingContext, email, treeNodeId.ToArray());

            return GetPagesForVerifiedJournals(treeNodeId);
        }

        public List<Page> GetPagesForVerifiedJournals(List<int> treeNodeId, bool fullSync = false)
        {
            if (treeNodeId == null || treeNodeId.Count == 0)
            {
                return new List<Page>();
            }

            var query = this.MeetingContext.Pages
                .AsNoTracking()
                .Where(x => x.JournalId.HasValue && treeNodeId.Contains(x.JournalId.Value) && x.Deleted == false)
                .OrderByDescending(x => x.Pinned)
                .ThenByDescending(x => x.Date);

            if (!fullSync)
            {
                return query.Take(50).ToList();
            }

            return query.ToList();
        }

        public Page GetPage(string email, int pageId)
        {
            var result = this.MeetingContext.Pages
                .AsNoTracking()
                .SingleOrDefault(x => x.PageId == pageId);
            if (result != null && result.JournalId.HasValue)
            {
                QueriesHelper.ValidateOnershipCall(this.MeetingContext, email, new int[] { result.JournalId.Value });
            }

            return result;
        }

        public Page GetPageById(int pageId)
        {
            return this.MeetingContext.Pages
                .AsNoTracking()
                .SingleOrDefault(x => x.PageId == pageId);
        }

        public Page GetPageByPublicHash(string publicHash)
        {
            if (string.IsNullOrEmpty(publicHash))
            {
                return null;
            }
            var result = this.MeetingContext.Pages
                .AsNoTracking()
                .SingleOrDefault(x => x.PublicHash == publicHash && x.Deleted == false);
            return result;
        }

        public List<Page> GetPagesByJournalIds(List<int> journalIds)
        {
            var pages = this.MeetingContext.Pages
                .AsNoTracking()
                .Where(x => x.JournalId.HasValue && journalIds.Contains(x.JournalId.Value) && x.Deleted == false)
                .OrderByDescending(x => x.Pinned)
                .ThenByDescending(x => x.Date)
                .Select(x => new Page
                {
                    PageId = x.PageId,
                    JournalId = x.JournalId,
                    Date = x.Date,
                    Subject = x.Subject,
                    Content = x.Content,
                    ContentType = x.ContentType,
                    Pinned = x.Pinned,
                    Deleted = x.Deleted,
                    PublicHash = x.PublicHash,
                    PlainText = x.PlainText
                })
                .ToList();

            return pages;
        }

        public List<Page> GetPagesWithoutPlainText(int count = 1000)
        {
            var result = this.MeetingContext.Pages
                .Where(x => (x.PlainText == null || x.PlainText == "") && x.Content != null)
                .OrderByDescending(x => x.PageId)
                .Take(count)
                .ToList();
            return result;
        }

        private static string EscapeLikePattern(string value)
        {
            return value
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_")
                .Replace("[", "\\[");
        }

        public (List<Page> Items, int TotalCount) SearchPages(List<int> verifiedJournalIds, List<string> tokens, int skip, int take)
        {
            if (verifiedJournalIds == null || verifiedJournalIds.Count == 0 || tokens == null || tokens.Count == 0)
            {
                return (new List<Page>(), 0);
            }

            const string searchCollation = "Latin1_General_100_CI_AI";

            var query = this.MeetingContext.Pages
                .AsNoTracking()
                .Where(x => x.JournalId.HasValue && verifiedJournalIds.Contains(x.JournalId.Value) && x.Deleted == false);

            foreach (var rawToken in tokens)
            {
                var normalizedToken = rawToken.Replace("ł", "l").Replace("Ł", "l");
                var pattern = "%" + EscapeLikePattern(normalizedToken) + "%";

                query = query.Where(x =>
                    (x.PlainText != null && x.PlainText != "" &&
                        EF.Functions.Like(
                            EF.Functions.Collate(x.PlainText.Replace("ł", "l").Replace("Ł", "l"), searchCollation),
                            pattern,
                            "\\"))
                    || (x.Subject != null &&
                        EF.Functions.Like(
                            EF.Functions.Collate(x.Subject.Replace("ł", "l").Replace("Ł", "l"), searchCollation),
                            pattern,
                            "\\"))
                    || ((x.PlainText == null || x.PlainText == "") && x.Content != null &&
                        EF.Functions.Like(
                            EF.Functions.Collate(x.Content.Replace("ł", "l").Replace("Ł", "l"), searchCollation),
                            pattern,
                            "\\"))
                );
            }

            var totalCount = query.Count();
            if (totalCount == 0)
            {
                return (new List<Page>(), 0);
            }

            var items = query
                .OrderByDescending(x => x.Pinned)
                .ThenByDescending(x => x.Date)
                .Skip(skip)
                .Take(take)
                .Select(x => new Page
                {
                    PageId = x.PageId,
                    JournalId = x.JournalId,
                    Date = x.Date,
                    Subject = x.Subject,
                    Pinned = x.Pinned,
                    Deleted = x.Deleted,
                    PlainText = x.PlainText,
                    Content = (x.PlainText == null || x.PlainText == "") ? x.Content : null
                })
                .ToList();

            return (items, totalCount);
        }
    }
}
