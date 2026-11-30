using System;
using System.Collections.Generic;

namespace ProductivityTools.Meetings.CoreObjects
{
    public class SearchPageResult
    {
        public int PageId { get; set; }
        public int? JournalId { get; set; }
        public string Path { get; set; }
        public string Subject { get; set; }
        public string Title { get; set; }
        public DateTime Date { get; set; }
        public bool Pinned { get; set; }
        public string Snippet { get; set; }
        public int MatchCount { get; set; }
    }

    public class SearchPagesResponse
    {
        public List<SearchPageResult> Items { get; set; } = new List<SearchPageResult>();
        public int TotalCount { get; set; }
        public bool HasMore { get; set; }
    }
}
