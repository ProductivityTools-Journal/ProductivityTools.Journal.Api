using AutoMapper;
using ProductivityTools.Meetings.CoreObjects;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Metadata.Ecma335;

namespace ProductivityTools.Meetings.Services
{
    public class TreeService : ITreeService
    {
        private readonly ITreeQueries TreeQueries;
        private readonly ITreeCommands TreeCommands;
        private readonly IJournalCommands MeetingCommands;
        private readonly IPermissionCommands PermissionCommands;
        private readonly IMeetingQueries MeetingQueries;

        readonly IMapper Mapper;

        public TreeService(ITreeQueries treeQueries, ITreeCommands treeCommands, IJournalCommands meetingCommands, IPermissionCommands permissionCommands, IMeetingQueries meetingQueries, IMapper mapper)
        {
            this.TreeQueries = treeQueries;
            this.TreeCommands = treeCommands;
            this.MeetingCommands = meetingCommands;
            this.PermissionCommands = permissionCommands;
            this.MeetingQueries = meetingQueries;
            this.Mapper = mapper;
        }

        private List<CoreObjects.Journal> GetNodes(string email, int parent, bool includeArchived = false)
        {
            var userJournals = this.TreeQueries.GetUserJournals(email, includeArchived);
            return BuildHierarchy(userJournals, parent, includeArchived);
        }

        private List<CoreObjects.Journal> BuildHierarchy(List<Database.Objects.Journal> userJournals, int parent, bool includeArchived = false)
        {
            var nodesByParent = userJournals
                .Where(x => includeArchived || !x.Archived)
                .Select(x => this.Mapper.Map<CoreObjects.Journal>(x))
                .ToLookup(x => x.ParentId);

            List<CoreObjects.Journal> GetChildren(int parentId)
            {
                var children = nodesByParent[parentId].OrderBy(x => x.Name).ToList();
                foreach (var child in children)
                {
                    child.Nodes = GetChildren(child.Id);
                }
                return children;
            }

            return GetChildren(parent);
        }

        private List<int> GetIds(List<CoreObjects.Journal> nodes)
        {
            List<int> result = new List<int>();

            foreach (var subnode in nodes)
            {
                result.Add(subnode.Id);
                var subtree = GetIds(subnode.Nodes);
                result.AddRange(subtree);
            }
            return result;
        }

        public List<int> GetFlatChildsId(string email, int parent, bool includeArchived = false)
        {
            var userJournals = this.TreeQueries.GetUserJournals(email, includeArchived);
            var childrenByParent = userJournals
                .Where(x => includeArchived || !x.Archived)
                .ToLookup(x => x.ParentId, x => x.JournalId);

            var result = new List<int>();
            var stack = new Stack<int>(childrenByParent[parent]);
            while (stack.Count > 0)
            {
                var currentId = stack.Pop();
                result.Add(currentId);
                foreach (var childId in childrenByParent[currentId])
                {
                    stack.Push(childId);
                }
            }
            return result;
        }

        public CoreObjects.Journal GetTree(string email, bool includeArchived = false)
        {
            var rootdb = TreeQueries.GetRoot();
            CoreObjects.Journal root = Mapper.Map<CoreObjects.Journal>(rootdb);
            var userJournals = this.TreeQueries.GetUserJournals(email, includeArchived);
            root.Nodes = BuildHierarchy(userJournals, rootdb.JournalId, includeArchived);
            return root;
        }

        //public List<CoreObjects.Journal> GetTreePaths(string email, List<int> treeIds)
        //{
        //    var result= new List<CoreObjects.Journal>();
        //    foreach(var  id in treeIds)
        //    {
        //        var treePath=GetTreePath(email, id);
        //        result.Add(treePath);
        //    }
        //    return result;
        //}

        ////gets and returns path to given page
        //private CoreObjects.Journal GetTreePath(string email, int treeId)
        //{
        //    List<CoreObjects.Journal> flatPath = new List<CoreObjects.Journal>();
        //    var lowestElement = TreeQueries.GetTreeNode(treeId);
        //    this.TreeQueries.ValidateOnershipCall(email, new int[] { lowestElement.JournalId });
        //    while (lowestElement != null && lowestElement.Name != "Root")
        //    {
        //        flatPath.Add(Mapper.Map<CoreObjects.Journal>(lowestElement));
        //        lowestElement = TreeQueries.GetTreeNode(lowestElement.ParentId.Value);
        //    }
        //    flatPath.Reverse();
        //    CoreObjects.Journal result = null;
        //    CoreObjects.Journal resultIterator = null;
        //    foreach (var item in flatPath)
        //    {
        //        if (result == null)
        //        {
        //            result = item;
        //            resultIterator = item;
        //            result.Parent = null;//I do not need it
        //            //dbcontext if contains the value it will place it automatically
        //        }
        //        else
        //        {
        //            resultIterator.Nodes.Add(item);
        //            resultIterator = item;
        //            item.Parent = null;
        //        }
        //    }
        //    return result;
        //}

        public int AddTreeNode(string email, int parentId, string name)
        {
            var root = this.TreeQueries.GetRoot();
            if (root == null || parentId != root.JournalId)
            {
                if (!this.TreeQueries.ValidateOnershipCall(email, new[] { parentId }))
                {
                    throw new UnauthorizedAccessException($"Access denied to parent folder {parentId}.");
                }
            }

            var result = this.TreeCommands.AddTreeNode(parentId, name);
            if (root != null && parentId == root.JournalId)
            {
                int userId = -1;
                if (email == "pwujczyk@google.com")
                {
                    userId = 3;
                }
                if (email == "pwujczyk@gmail.com")
                {
                    userId = 1;
                }
                if (email == "malgorzata.wujczyk@gmail.com")
                {
                    userId = 4;
                }
                this.PermissionCommands.AddOwner(userId, result.JournalId);
            }
            return result.JournalId;
        }

        public int Delete(string email, int treeId)
        {
            List<CoreObjects.Journal> subTreeNodes = GetNodes(email, treeId, includeArchived: true);
            subTreeNodes.Add(this.Mapper.Map<CoreObjects.Journal>(this.TreeQueries.GetTreeNode(treeId)));
            var treesIds = subTreeNodes.Select(x => x.Id);
            int meetingRemoved = this.MeetingCommands.Delete(treesIds);
            int treeNodeRemoved = this.TreeCommands.Delete(treesIds);
            return meetingRemoved + treeNodeRemoved;
        }

        public void MoveTree(int sourceId, int targetId)
        {
            this.TreeCommands.Move(sourceId, targetId);
        }

        public CoreObjects.Journal RenameJournal(int journalId, string newName)
        {
            var r = this.TreeCommands.RenameJournal(journalId, newName);
            return this.Mapper.Map<CoreObjects.Journal>(r);
        }
        public int AddIfDoesNotExists(string email, int parentId, string journalName)
        {
            var jounnalId = this.TreeCommands.CheckIfTreeNodeExists(parentId, journalName);
            if (jounnalId == null)
            {
                jounnalId = this.AddTreeNode(email, parentId, journalName);
            }
            return jounnalId.Value;
        }

        public string GetPublicHash(string email, int journalId)
        {
            var hasPermission = this.TreeQueries.ValidateOnershipCall(email, new int[] { journalId });
            if (!hasPermission)
            {
                throw new UnauthorizedAccessException();
            }
            return this.TreeCommands.GetPublicHash(journalId);
        }

        public CoreObjects.Journal SetInboxName(string email, int journalId, string inboxName)
        {
            var hasPermission = this.TreeQueries.ValidateOnershipCall(email, new int[] { journalId });
            if (!hasPermission)
            {
                throw new UnauthorizedAccessException();
            }
            var r = this.TreeCommands.SetInboxName(journalId, inboxName);
            return this.Mapper.Map<CoreObjects.Journal>(r);
        }

        public CoreObjects.Journal RemoveInboxName(string email, int journalId)
        {
            var hasPermission = this.TreeQueries.ValidateOnershipCall(email, new int[] { journalId });
            if (!hasPermission)
            {
                throw new UnauthorizedAccessException();
            }
            var r = this.TreeCommands.RemoveInboxName(journalId);
            return this.Mapper.Map<CoreObjects.Journal>(r);
        }

        public CoreObjects.Journal SetGetTaskInbox(string email, int journalId, int getTaskInboxElementId, string getTaskInboxName)
        {
            if (journalId <= 0)
            {
                throw new ArgumentException("Valid JournalId is required.", nameof(journalId));
            }
            if (getTaskInboxElementId <= 0)
            {
                throw new ArgumentException("Valid GetTaskInboxElementId is required.", nameof(getTaskInboxElementId));
            }

            var hasPermission = this.TreeQueries.ValidateOnershipCall(email, new int[] { journalId });
            if (!hasPermission)
            {
                throw new UnauthorizedAccessException();
            }

            var r = this.TreeCommands.SetGetTaskInbox(journalId, getTaskInboxElementId, getTaskInboxName);
            if (r == null)
            {
                throw new KeyNotFoundException($"Journal {journalId} not found.");
            }
            return this.Mapper.Map<CoreObjects.Journal>(r);
        }

        public CoreObjects.Journal RemoveGetTaskInbox(string email, int journalId)
        {
            if (journalId <= 0)
            {
                throw new ArgumentException("Valid JournalId is required.", nameof(journalId));
            }

            var hasPermission = this.TreeQueries.ValidateOnershipCall(email, new int[] { journalId });
            if (!hasPermission)
            {
                throw new UnauthorizedAccessException();
            }

            var r = this.TreeCommands.RemoveGetTaskInbox(journalId);
            if (r == null)
            {
                throw new KeyNotFoundException($"Journal {journalId} not found.");
            }
            return this.Mapper.Map<CoreObjects.Journal>(r);
        }

        public (int JournalId, int InboxElementId, string InboxName)? ResolveDefaultGetTaskInbox(int journalId)
        {
            if (journalId <= 0)
            {
                return null;
            }

            var ancestors = this.TreeQueries.GetJournalAncestors(journalId);
            var matched = ancestors?.FirstOrDefault(x => x.GetTaskInboxElementId.HasValue && x.GetTaskInboxElementId.Value > 0);
            if (matched == null)
            {
                return null;
            }

            return (matched.JournalId, matched.GetTaskInboxElementId.Value, matched.GetTaskInboxName);
        }

        public void RefreshGetTaskInboxName(int journalId, string getTaskInboxName)
        {
            if (journalId <= 0 || string.IsNullOrWhiteSpace(getTaskInboxName))
            {
                return;
            }
            this.TreeCommands.UpdateGetTaskInboxName(journalId, getTaskInboxName);
        }

        public CoreObjects.Journal ArchiveJournal(string email, int journalId, bool archived = true)
        {
            var hasPermission = this.TreeQueries.ValidateOnershipCall(email, new int[] { journalId });
            if (!hasPermission)
            {
                throw new UnauthorizedAccessException();
            }
            var r = this.TreeCommands.ArchiveJournal(journalId, archived);
            return this.Mapper.Map<CoreObjects.Journal>(r);
        }
    }
}
