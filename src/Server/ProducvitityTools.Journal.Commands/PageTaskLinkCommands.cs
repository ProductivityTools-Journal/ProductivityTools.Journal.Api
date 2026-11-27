using Microsoft.EntityFrameworkCore;
using ProductivityTools.Meetings.Database;
using ProductivityTools.Meetings.Database.Objects;
using System.Linq;

namespace ProducvitityTools.Meetings.Commands
{
    public interface IPageTaskLinkCommands
    {
        PageTaskLink Add(PageTaskLink link);
    }

    public class PageTaskLinkCommands : IPageTaskLinkCommands
    {
        private readonly MeetingContext MeetingContext;

        public PageTaskLinkCommands(MeetingContext context)
        {
            this.MeetingContext = context;
        }

        public PageTaskLink Add(PageTaskLink link)
        {
            try
            {
                this.MeetingContext.PageTaskLinks.Add(link);
                this.MeetingContext.SaveChanges();
                return link;
            }
            catch (DbUpdateException)
            {
                this.MeetingContext.Entry(link).State = EntityState.Detached;
                var existing = this.MeetingContext.PageTaskLinks
                    .AsNoTracking()
                    .SingleOrDefault(x => x.ClientTaskId == link.ClientTaskId);
                if (existing != null)
                {
                    return existing;
                }
                throw;
            }
        }
    }
}
