using System.Collections.Generic;
using ProductivityTools.Meetings.Database.Objects;

namespace ProducvitityTools.Meetings.Queries
{
    public interface IMeetingQueries
    {
        List<Page> GetPages();
        List<Page> GetPages(string email, List<int> treeNodeIds);
        List<Page> GetPagesForVerifiedJournals(List<int> treeNodeIds, bool fullSync = false);
        Page GetPage(string email, int id);
        Page GetPageById(int id);
        Page GetPageByPublicHash(string publicHash);
        List<Page> GetPagesByJournalIds(List<int> journalIds);
        List<Page> GetPagesWithoutPlainText(int count = 1000);
        (List<Page> Items, int TotalCount) SearchPages(List<int> verifiedJournalIds, List<string> tokens, int skip, int take);

        string GetServerName();
    }
}