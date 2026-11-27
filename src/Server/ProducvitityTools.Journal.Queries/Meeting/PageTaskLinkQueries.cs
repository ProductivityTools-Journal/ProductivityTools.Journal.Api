using Microsoft.EntityFrameworkCore;
using ProductivityTools.Meetings.Database;
using ProductivityTools.Meetings.Database.Objects;
using System;
using System.Linq;

namespace ProducvitityTools.Meetings.Queries
{
    public interface IPageTaskLinkQueries
    {
        PageTaskLink GetByClientTaskId(Guid clientTaskId);
    }

    public class PageTaskLinkQueries : IPageTaskLinkQueries
    {
        private readonly MeetingContext MeetingContext;

        public PageTaskLinkQueries(MeetingContext context)
        {
            this.MeetingContext = context;
        }

        public PageTaskLink GetByClientTaskId(Guid clientTaskId)
        {
            return this.MeetingContext.PageTaskLinks
                .AsNoTracking()
                .SingleOrDefault(x => x.ClientTaskId == clientTaskId);
        }
    }
}
