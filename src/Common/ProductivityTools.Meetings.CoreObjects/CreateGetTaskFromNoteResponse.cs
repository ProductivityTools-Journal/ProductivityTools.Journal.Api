namespace ProductivityTools.Meetings.CoreObjects
{
    public class CreateGetTaskFromNoteResponse
    {
        public int GetTaskElementId { get; set; }
        public string GetTaskUrl { get; set; }
        public int InboxElementId { get; set; }
        public string InboxName { get; set; }
        public bool AlreadyExisted { get; set; }
    }
}
