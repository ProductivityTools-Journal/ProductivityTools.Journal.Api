using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProductivityTools.Journal.WebApi;
using ProductivityTools.Journal.WebApi.Controllers;
using ProductivityTools.Meetings.CoreObjects;
using ProductivityTools.Meetings.Services;
using ProductivityTools.Meetings.WebApi.Helpers;
using ProducvitityTools.Meetings.Queries;

namespace ProductivityTools.Meetings.WebApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class TreeController : JlController
    {
        readonly IMapper Mapper;
        readonly ITreeService TreeServices;
        readonly IPageService PageService;

        public TreeController(ITreeService treeService, IPageService pageService, IMapper mapper)
        {
            this.TreeServices = treeService;
            this.PageService = pageService;
            this.Mapper = mapper;
        }

        [HttpPost]
        [Authorize]
        [AuthenticatedUsers]
        [Route(Consts.TreeControlerGet)]
        public CoreObjects.Journal GetTree(GetTreeRequest request)
        {
            var result = TreeServices.GetTree(UserEmail, request?.IncludeArchived ?? false);
            return result;
        }

        //[HttpPost]
        //[Route("GetJournalsPath")]
        //public List<CoreObjects.Journal> GetJournalPath(GetJournalPathRequest request)
        //{
        //    var result = TreeServices.GetTreePaths(UserEmail, request.JournalIds);
        //    return result;
        //}

        [HttpPost]
        [Authorize]
        [Route(Consts.TreeControlerNewNode)]
        public int AddTreeNode(NewTreeNodeRequest request)
        {
            //if uncoment I need tocreate eventlog on the server. I do not know if I need it. 
            //EventLog.WriteEntry("PT.Journak.api", "started request add treenode", EventLogEntryType.Warning);
            //EventLog.WriteEntry("PT.Journak.api", base.UserEmail, EventLogEntryType.Warning);
            var result=this.TreeServices.AddTreeNode(base.UserEmail, request.ParentId, request.Name);
            return result;
        }


        [HttpPost]
        [Authorize]
        [AuthenticatedUsers]
        [Route(Consts.TreeControlerDelete)]
        public int Delete(RemoveTreeNodeRequest removeTreeNodeRequest)
        {
            int removed = this.TreeServices.Delete(UserEmail, removeTreeNodeRequest.TreeId);
            return removed;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.TreeControlerGetTreeName)]
        public string GetTreeName(GetTreeNameRequest getTreName)
        {
            return "pawel";
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.TreeControllerMoveName)]
        public IActionResult MoveTree(MoveTreeRequest request)
        {
            this.TreeServices.MoveTree(request.SourceId, request.ParentTargetId);
            return Ok();
        }

        [HttpPost]
        [Authorize]
        [Route("Rename")]
        public CoreObjects.Journal Rename(RenameJournalRequst request)
        {
            var r = this.TreeServices.RenameJournal(request.JournalId, request.NewName);
            return r;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.GetPublicHash)]
        public string GetPublicHash(JournalId request)
        {
            var r = this.TreeServices.GetPublicHash(UserEmail, request.Id.Value);
            return r;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.SetInboxName)]
        public CoreObjects.Journal SetInboxName(SetInboxNameRequest request)
        {
            var r = this.TreeServices.SetInboxName(UserEmail, request.JournalId, request.InboxName);
            return r;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.RemoveInboxName)]
        public CoreObjects.Journal RemoveInboxName(JournalId request)
        {
            var r = this.TreeServices.RemoveInboxName(UserEmail, request.Id.Value);
            return r;
        }

        [HttpPost]
        [Authorize]
        [AuthenticatedUsers]
        [Route(Consts.SetGetTaskInbox)]
        public ActionResult<CoreObjects.Journal> SetGetTaskInbox(SetGetTaskInboxRequest request)
        {
            if (request == null)
            {
                return BadRequest("Request body is required.");
            }

            try
            {
                var r = this.TreeServices.SetGetTaskInbox(
                    UserEmail,
                    request.JournalId,
                    request.GetTaskInboxElementId,
                    request.GetTaskInboxName);
                return Ok(r);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (KeyNotFoundException)
            {
                return NotFound();
            }
            catch (UnauthorizedAccessException)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
        }

        [HttpPost]
        [Authorize]
        [AuthenticatedUsers]
        [Route(Consts.RemoveGetTaskInbox)]
        public ActionResult<CoreObjects.Journal> RemoveGetTaskInbox(RemoveGetTaskInboxRequest request)
        {
            if (request == null)
            {
                return BadRequest("Request body is required.");
            }

            try
            {
                var r = this.TreeServices.RemoveGetTaskInbox(UserEmail, request.JournalId);
                return Ok(r);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
            catch (KeyNotFoundException)
            {
                return NotFound();
            }
            catch (UnauthorizedAccessException)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.Archive)]
        public CoreObjects.Journal Archive(ArchiveJournalRequest request)
        {
            var r = this.TreeServices.ArchiveJournal(UserEmail, request.JournalId, request.Archived);
            return r;
        }

        [HttpPost]
        [Authorize]
        [Route(Consts.Unarchive)]
        public CoreObjects.Journal Unarchive(ArchiveJournalRequest request)
        {
            var r = this.TreeServices.ArchiveJournal(UserEmail, request.JournalId, false);
            return r;
        }

        [HttpGet]
        [Route("Public/{publicHash}")]
        public IActionResult GetPublic(string publicHash)
        {
            var result = this.PageService.GetPublicPages(publicHash);
            if (result == null)
            {
                return NotFound();
            }

            if (HttpContext.Request.Query.ContainsKey("table") && !HttpContext.Request.Query.ContainsKey("json"))
            {
                var html = HtmlTableRenderer.RenderPagesTable(result);
                return Content(html, "text/html", System.Text.Encoding.UTF8);
            }

            return Ok(result);
        }
    }
}
