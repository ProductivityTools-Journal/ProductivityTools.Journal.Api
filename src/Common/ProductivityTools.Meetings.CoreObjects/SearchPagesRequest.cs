namespace ProductivityTools.Meetings.CoreObjects
{
    public class SearchPagesRequest
    {
        public string Query { get; set; }
        public int? JournalId { get; set; }
        public bool IncludeArchived { get; set; }
        public int Take { get; set; } = 30;
        public int Skip { get; set; } = 0;
    }
}
