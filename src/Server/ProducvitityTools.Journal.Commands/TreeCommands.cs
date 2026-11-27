using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using ProductivityTools.Journal.Database;
using ProductivityTools.Meetings.Database;
using ProductivityTools.Meetings.Database.Objects;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace ProducvitityTools.Meetings.Commands
{

    public interface ITreeCommands
    {
        Journal AddTreeNode(int parentId, string name);
        int Delete(IEnumerable<int> treeIds);
        void Move(int sourceId, int targetId);

        Journal RenameJournal(int journalId, string newName);
        int? CheckIfTreeNodeExists(int parentId, string name);
        string GetPublicHash(int journalId);
        Journal SetInboxName(int journalId, string inboxName);
        Journal RemoveInboxName(int journalId);
        Journal SetGetTaskInbox(int journalId, int getTaskInboxElementId, string getTaskInboxName);
        Journal RemoveGetTaskInbox(int journalId);
        Journal UpdateGetTaskInboxName(int journalId, string getTaskInboxName);
        Journal ArchiveJournal(int journalId, bool archived = true);
    }

    public class TreeCommands : ITreeCommands
    {
        MeetingContext MeetingContext;

        public TreeCommands(MeetingContext context)
        {
            this.MeetingContext = context;
        }

        public Journal AddTreeNode(int parentId, string name)
        {
            Journal tree = new Journal() { ParentId = parentId, Name = name };
            this.MeetingContext.Journal.Add(tree);
            this.MeetingContext.SaveChanges();
            return tree;
        }

        public int Delete(IEnumerable<int> treeIds)
        {
            var affected = this.MeetingContext.Journal
                .Where(x => treeIds.Contains(x.JournalId))
                .ExecuteUpdate(s => s.SetProperty(j => j.Deleted, true));

            return affected;
        }

        public void Move(int source, int target)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == source).FirstOrDefault();
            if (sourceElement == null)
            {
                return;
            }
            sourceElement.ParentId = target;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
        }

        public Journal RenameJournal(int journalId, string newName)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.Name = newName;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }

        public int? CheckIfTreeNodeExists(int parentId, string name)
        {
            var journals = this.MeetingContext.Journal.FirstOrDefault(x => x.ParentId == parentId && x.Name == name);
            return journals?.JournalId;
        }

        public string GetPublicHash(int journalId)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            if (!string.IsNullOrEmpty(sourceElement.PublicHash))
            {
                return sourceElement.PublicHash;
            }
            var hash = Guid.NewGuid().ToString("N");
            sourceElement.PublicHash = hash;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return hash;
        }

        public Journal SetInboxName(int journalId, string inboxName)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.InboxName = inboxName;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }

        public Journal RemoveInboxName(int journalId)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.InboxName = null;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }

        public Journal SetGetTaskInbox(int journalId, int getTaskInboxElementId, string getTaskInboxName)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.GetTaskInboxElementId = getTaskInboxElementId;
            sourceElement.GetTaskInboxName = getTaskInboxName;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }

        public Journal RemoveGetTaskInbox(int journalId)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.GetTaskInboxElementId = null;
            sourceElement.GetTaskInboxName = null;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }

        public Journal UpdateGetTaskInboxName(int journalId, string getTaskInboxName)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.GetTaskInboxName = getTaskInboxName;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }

        public Journal ArchiveJournal(int journalId, bool archived = true)
        {
            var sourceElement = this.MeetingContext.Journal.Where(x => x.JournalId == journalId).FirstOrDefault();
            if (sourceElement == null)
            {
                return null;
            }
            sourceElement.Archived = archived;
            MeetingContext.Update(sourceElement);
            MeetingContext.SaveChanges();
            return sourceElement;
        }
    }
}
