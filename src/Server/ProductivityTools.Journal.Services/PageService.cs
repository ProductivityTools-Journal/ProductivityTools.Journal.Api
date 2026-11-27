using AutoMapper;
using ProductivityTools.Meetings.CoreObjects;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ProductivityTools.Meetings.Services
{
    public class PageService : IPageService
    {
        IMeetingQueries MeetingQueries;
        IJournalCommands MeetingCommand;
        ITreeService TreeService;
        ITreeQueries TreeQueries;
        readonly IMapper Mapper;

        public PageService(IMeetingQueries meetingQueries, IJournalCommands meetingCommands, ITreeService treeService, ITreeQueries treeQueries, IMapper mapper)
        {
            this.MeetingQueries = meetingQueries;
            this.TreeService = treeService;
            this.TreeQueries = treeQueries;
            this.MeetingCommand = meetingCommands;
            this.Mapper = mapper;
        }

        public List<CoreObjects.Page> GetPages(string email, int? treeNodeId, bool drillDown, bool fullSync = false)
        {
            if (treeNodeId.HasValue)
            {
                return GetPagesInternal(email, treeNodeId.Value, drillDown, fullSync);

            }
            else
            {
                if (drillDown)
                {
                    return this.Mapper.Map<List<CoreObjects.Page>>(this.MeetingQueries.GetPages());
                }
                else
                {
                    return new List<CoreObjects.Page>();
                }
            }
        }

        public List<CoreObjects.Page> GetPagesInternal(string email, int treeNodeId, bool drillDown, bool fullSync = false)
        {
            var root = this.TreeQueries.GetRoot();
            var trees = new List<int>();

            if (treeNodeId == root.JournalId)
            {
                if (drillDown)
                {
                    trees.AddRange(this.TreeService.GetFlatChildsId(email, root.JournalId));
                }
            }
            else
            {
                if (!this.TreeQueries.ValidateOnershipCall(email, new[] { treeNodeId }))
                {
                    throw new UnauthorizedAccessException();
                }
                trees.Add(treeNodeId);

                if (drillDown)
                {
                    trees.AddRange(this.TreeQueries.GetFlatChildsIdPublic(treeNodeId));
                }
            }

            var dbResult = this.MeetingQueries.GetPagesForVerifiedJournals(trees, fullSync);
            var result = this.Mapper.Map<List<CoreObjects.Page>>(dbResult);
            return result;
        }

        public CoreObjects.Page SavePage(string email, CoreObjects.Page page)
        {
            if (page == null)
            {
                throw new ArgumentException("Page is required.", nameof(page));
            }

            if (!page.JournalId.HasValue || page.JournalId.Value <= 0)
            {
                throw new ArgumentException("Valid JournalId is required.", nameof(page));
            }

            int[] journalIdsToVerify;
            if (page.PageId.HasValue)
            {
                if (page.PageId.Value <= 0)
                {
                    throw new ArgumentException("Valid PageId is required when updating an existing page.", nameof(page));
                }

                var existingPage = this.MeetingQueries.GetPageById(page.PageId.Value);
                if (existingPage == null || existingPage.Deleted)
                {
                    throw new KeyNotFoundException($"Page {page.PageId.Value} not found.");
                }

                if (!existingPage.JournalId.HasValue)
                {
                    throw new UnauthorizedAccessException();
                }

                journalIdsToVerify = existingPage.JournalId.Value == page.JournalId.Value
                    ? new[] { existingPage.JournalId.Value }
                    : new[] { existingPage.JournalId.Value, page.JournalId.Value };
            }
            else
            {
                journalIdsToVerify = new[] { page.JournalId.Value };
            }

            if (!this.TreeQueries.ValidateOnershipCall(email, journalIdsToVerify))
            {
                throw new UnauthorizedAccessException();
            }

            var dbPage = this.Mapper.Map<Database.Objects.Page>(page);
            var savedPage = this.MeetingCommand.Save(dbPage);
            return this.Mapper.Map<CoreObjects.Page>(savedPage);
        }

        public void UpdatePage(string email, CoreObjects.Page page)
        {
            if (page == null)
            {
                throw new ArgumentException("Page is required.", nameof(page));
            }

            if (!page.PageId.HasValue || page.PageId.Value <= 0)
            {
                throw new ArgumentException("Valid PageId is required.", nameof(page));
            }

            if (!page.JournalId.HasValue || page.JournalId.Value <= 0)
            {
                throw new ArgumentException("Valid JournalId is required.", nameof(page));
            }

            var existingPage = this.MeetingQueries.GetPageById(page.PageId.Value);
            if (existingPage == null || existingPage.Deleted)
            {
                throw new KeyNotFoundException($"Page {page.PageId.Value} not found.");
            }

            if (!existingPage.JournalId.HasValue)
            {
                throw new UnauthorizedAccessException();
            }

            var journalIdsToVerify = existingPage.JournalId.Value == page.JournalId.Value
                ? new[] { existingPage.JournalId.Value }
                : new[] { existingPage.JournalId.Value, page.JournalId.Value };

            if (!this.TreeQueries.ValidateOnershipCall(email, journalIdsToVerify))
            {
                throw new UnauthorizedAccessException();
            }

            var dbPage = this.Mapper.Map<Database.Objects.Page>(page);
            this.MeetingCommand.Update(dbPage);
        }

        public void DeletePage(string email, int meetingId)
        {
            var meeting = this.MeetingQueries.GetPage(email, meetingId);
            if (meeting == null)
            {
                return;
            }

            this.MeetingCommand.Delete(meeting);
        }

        public string GetPublicHash(string email, int pageId)
        {
            var page = this.MeetingQueries.GetPage(email, pageId);
            if (!string.IsNullOrEmpty(page.PublicHash))
            {
                return page.PublicHash;
            }
            var hash = Guid.NewGuid().ToString("N");
            page.PublicHash = hash;
            this.MeetingCommand.Update(page);
            return hash;
        }

        public CoreObjects.Page GetPublicPage(string publicHash)
        {
            var dbPage = this.MeetingQueries.GetPageByPublicHash(publicHash);
            if (dbPage == null)
            {
                return null;
            }
            var result = this.Mapper.Map<CoreObjects.Page>(dbPage);
            if (dbPage.JournalId.HasValue)
            {
                result.Path = this.TreeQueries.GetJournalPath(dbPage.JournalId.Value);
            }
            return result;
        }

        public List<CoreObjects.Page> GetPublicPages(string publicHash)
        {
            var rootJournal = this.TreeQueries.GetJournalByPublicHash(publicHash);
            if (rootJournal == null)
            {
                return new List<CoreObjects.Page>();
            }

            var journalIds = new List<int>() { rootJournal.JournalId };
            journalIds.AddRange(this.TreeQueries.GetFlatChildsIdPublic(rootJournal.JournalId));

            var journalPaths = this.TreeQueries.GetJournalPaths(journalIds);
            var dbPages = this.MeetingQueries.GetPagesByJournalIds(journalIds);
            var result = this.Mapper.Map<List<CoreObjects.Page>>(dbPages);
            foreach (var page in result)
            {
                if (page.JournalId.HasValue && journalPaths.TryGetValue(page.JournalId.Value, out var path))
                {
                    page.Path = path;
                }
            }
            return result;
        }
    }
}
