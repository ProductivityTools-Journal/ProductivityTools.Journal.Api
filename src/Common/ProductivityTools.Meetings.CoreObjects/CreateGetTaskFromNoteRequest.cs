namespace ProductivityTools.Meetings.CoreObjects
{
    public class CreateGetTaskFromNoteRequest
    {
        public string ClientTaskId { get; set; }
        public int PageId { get; set; }
        public int JournalId { get; set; }
        public string Title { get; set; }
        public string DetailsText { get; set; }
        public string PageTitle { get; set; }
        public int? OverrideInboxElementId { get; set; }
    }
}
