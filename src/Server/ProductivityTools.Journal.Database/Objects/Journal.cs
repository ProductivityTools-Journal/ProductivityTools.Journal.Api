using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace ProductivityTools.Meetings.Database.Objects
{
    public class Journal
    {
        public int JournalId { get; set; }
        public int? ParentId { get; set; }
        public string Name { get; set; }
        public bool Deleted { get; set; }
        public string PublicHash { get; set; }
        public string InboxName { get; set; }
        public bool Archived { get; set; }
        public int? GetTaskInboxElementId { get; set; }
        public string GetTaskInboxName { get; set; }
    }
}
