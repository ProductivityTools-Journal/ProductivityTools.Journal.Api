using System;

namespace ProductivityTools.Meetings.Database.Objects
{
    public class PageTaskLink
    {
        public int PageTaskLinkId { get; set; }
        public Guid ClientTaskId { get; set; }
        public int PageId { get; set; }
        public int JournalId { get; set; }
        public int GetTaskElementId { get; set; }
        public int GetTaskInboxElementId { get; set; }
        public string GetTaskInboxName { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
