using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using ProductivityTools.Journal.WebApi.Services;
using ProductivityTools.Meetings.CoreObjects;
using ProductivityTools.Meetings.Database.Objects;
using ProductivityTools.Meetings.Services;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;

namespace ProductivityTools.Journal.WebApi.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    [AuthenticatedUsers]
    public class GetTaskController : JlController
    {
        private static readonly JsonSerializerOptions PlateJsonOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly IGetTaskClient _getTaskClient;
        private readonly ITreeService _treeService;
        private readonly ITreeQueries _treeQueries;
        private readonly IMeetingQueries _meetingQueries;
        private readonly IPageTaskLinkQueries _pageTaskLinkQueries;
        private readonly IPageTaskLinkCommands _pageTaskLinkCommands;
        private readonly IConfiguration _configuration;

        public GetTaskController(
            IGetTaskClient getTaskClient,
            ITreeService treeService,
            ITreeQueries treeQueries,
            IMeetingQueries meetingQueries,
            IPageTaskLinkQueries pageTaskLinkQueries,
            IPageTaskLinkCommands pageTaskLinkCommands,
            IConfiguration configuration)
        {
            _getTaskClient = getTaskClient;
            _treeService = treeService;
            _treeQueries = treeQueries;
            _meetingQueries = meetingQueries;
            _pageTaskLinkQueries = pageTaskLinkQueries;
            _pageTaskLinkCommands = pageTaskLinkCommands;
            _configuration = configuration;
        }

        [HttpGet]
        [Route("Inboxes")]
        public async Task<ActionResult<List<GetTaskInboxDto>>> GetInboxes()
        {
            try
            {
                var authHeader = Request?.Headers["Authorization"].ToString();
                var inboxes = await _getTaskClient.GetInboxesAsync(authHeader, HttpContext?.RequestAborted ?? default);
                return Ok(inboxes);
            }
            catch (GetTaskClientException ex)
            {
                return MapClientException(ex);
            }
        }

        [HttpPost]
        [Route("Tasks")]
        public async Task<ActionResult<CreateGetTaskFromNoteResponse>> CreateTask([FromBody] CreateGetTaskFromNoteRequest request)
        {
            if (request == null)
            {
                return BadRequest(new { code = "INVALID_REQUEST", message = "Request body is required." });
            }

            if (string.IsNullOrWhiteSpace(request.ClientTaskId) ||
                !Guid.TryParse(request.ClientTaskId, out var clientTaskGuid) ||
                clientTaskGuid == Guid.Empty)
            {
                return BadRequest(new { code = "INVALID_CLIENT_TASK_ID", message = "A valid non-empty GUID clientTaskId is required." });
            }

            var trimmedTitle = request.Title?.Trim();
            if (string.IsNullOrWhiteSpace(trimmedTitle))
            {
                return BadRequest(new { code = "INVALID_TITLE", message = "Task title is required." });
            }

            if (request.PageId <= 0 || request.JournalId <= 0)
            {
                return BadRequest(new { code = "INVALID_IDS", message = "Valid pageId and journalId are required." });
            }

            if (request.OverrideInboxElementId.HasValue && request.OverrideInboxElementId.Value <= 0)
            {
                return BadRequest(new { code = "INVALID_INBOX_ID", message = "overrideInboxElementId must be a positive integer." });
            }

            var existingPage = _meetingQueries.GetPageById(request.PageId);
            if (existingPage == null || existingPage.Deleted)
            {
                return NotFound(new { code = "PAGE_NOT_FOUND", message = $"Page {request.PageId} was not found." });
            }

            if (!existingPage.JournalId.HasValue)
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var journalIdsToVerify = existingPage.JournalId.Value == request.JournalId
                ? new[] { request.JournalId }
                : new[] { request.JournalId, existingPage.JournalId.Value };

            if (!_treeQueries.ValidateOnershipCall(UserEmail, journalIdsToVerify))
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var existingLink = _pageTaskLinkQueries.GetByClientTaskId(clientTaskGuid);
            if (existingLink != null)
            {
                if (!_treeQueries.ValidateOnershipCall(UserEmail, new[] { existingLink.JournalId }))
                {
                    return StatusCode(StatusCodes.Status403Forbidden);
                }

                return Ok(new CreateGetTaskFromNoteResponse
                {
                    GetTaskElementId = existingLink.GetTaskElementId,
                    GetTaskUrl = BuildGetTaskUrl(existingLink.GetTaskElementId),
                    InboxElementId = existingLink.GetTaskInboxElementId,
                    InboxName = existingLink.GetTaskInboxName,
                    AlreadyExisted = true
                });
            }

            int targetInboxElementId;
            int? resolvedSourceJournalId = null;
            string cachedInboxName = null;

            if (request.OverrideInboxElementId.HasValue)
            {
                targetInboxElementId = request.OverrideInboxElementId.Value;
            }
            else
            {
                var resolved = _treeService.ResolveDefaultGetTaskInbox(request.JournalId);
                if (!resolved.HasValue)
                {
                    return BadRequest(new
                    {
                        code = "NO_DEFAULT_INBOX",
                        message = "No default GetTask3 inbox is configured for this journal root."
                    });
                }

                resolvedSourceJournalId = resolved.Value.JournalId;
                targetInboxElementId = resolved.Value.InboxElementId;
                cachedInboxName = resolved.Value.InboxName;
            }

            var sourceUrl = BuildJournalPageUrl(request.JournalId, request.PageId);
            var detailsJson = BuildPlateDetailsJson(trimmedTitle, sourceUrl, request.DetailsText);
            var taskName = trimmedTitle.Length > 250 ? trimmedTitle.Substring(0, 250) : trimmedTitle;

            GetTaskAddToInboxResponse upstreamResponse;
            try
            {
                var authHeader = Request?.Headers["Authorization"].ToString();
                upstreamResponse = await _getTaskClient.AddToInboxAsync(
                    new GetTaskAddToInboxRequest
                    {
                        InboxElementId = targetInboxElementId,
                        Name = taskName,
                        Details = detailsJson,
                        DetailsType = "Slate",
                        ExternalId = $"journal:{clientTaskGuid:D}",
                        SourceUrl = sourceUrl
                    },
                    authHeader,
                    HttpContext?.RequestAborted ?? default);
            }
            catch (GetTaskClientException ex)
            {
                return MapClientException(ex);
            }

            var effectiveInboxElementId = upstreamResponse.ParentId > 0 ? upstreamResponse.ParentId : targetInboxElementId;
            var effectiveInboxName = !string.IsNullOrWhiteSpace(upstreamResponse.InboxName)
                ? upstreamResponse.InboxName
                : cachedInboxName;

            if (resolvedSourceJournalId.HasValue &&
                !string.IsNullOrWhiteSpace(upstreamResponse.InboxName) &&
                !string.Equals(cachedInboxName, upstreamResponse.InboxName, StringComparison.Ordinal))
            {
                try
                {
                    _treeService.RefreshGetTaskInboxName(resolvedSourceJournalId.Value, upstreamResponse.InboxName);
                }
                catch
                {
                    // Best-effort cache refresh; do not fail after task creation succeeded
                }
            }

            var savedLink = _pageTaskLinkCommands.Add(new PageTaskLink
            {
                ClientTaskId = clientTaskGuid,
                PageId = request.PageId,
                JournalId = request.JournalId,
                GetTaskElementId = upstreamResponse.ElementId,
                GetTaskInboxElementId = effectiveInboxElementId,
                GetTaskInboxName = effectiveInboxName,
                CreatedAt = DateTime.UtcNow
            });

            var finalElementId = savedLink?.GetTaskElementId > 0 ? savedLink.GetTaskElementId : upstreamResponse.ElementId;
            var finalInboxId = savedLink?.GetTaskInboxElementId > 0 ? savedLink.GetTaskInboxElementId : effectiveInboxElementId;
            var finalInboxName = !string.IsNullOrWhiteSpace(savedLink?.GetTaskInboxName) ? savedLink.GetTaskInboxName : effectiveInboxName;

            return Ok(new CreateGetTaskFromNoteResponse
            {
                GetTaskElementId = finalElementId,
                GetTaskUrl = BuildGetTaskUrl(finalElementId),
                InboxElementId = finalInboxId,
                InboxName = finalInboxName,
                AlreadyExisted = upstreamResponse.AlreadyExisted
            });
        }

        internal static string BuildPlateDetailsJson(string title, string sourceUrl, string detailsText)
        {
            var blocks = new List<object>
            {
                new
                {
                    type = "title",
                    children = new object[]
                    {
                        new { text = title }
                    }
                },
                new
                {
                    type = "p",
                    children = new object[]
                    {
                        new { text = "Zadanie utworzone w " },
                        new
                        {
                            type = "a",
                            url = sourceUrl,
                            children = new object[]
                            {
                                new { text = "notatce" }
                            }
                        },
                        new { text = "" }
                    }
                }
            };

            if (!string.IsNullOrWhiteSpace(detailsText))
            {
                var lines = detailsText.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var rawLine in lines)
                {
                    if (!string.IsNullOrWhiteSpace(rawLine))
                    {
                        blocks.Add(new
                        {
                            type = "p",
                            children = new object[]
                            {
                                new { text = rawLine }
                            }
                        });
                    }
                }
            }

            return JsonSerializer.Serialize(blocks, PlateJsonOptions);
        }

        private string BuildJournalPageUrl(int journalId, int pageId)
        {
            var baseUrl = _configuration?["Journal:PublicBaseUrl"];
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                baseUrl = "https://journal.productivitytools.top";
            }
            return $"{baseUrl.TrimEnd('/')}/List?treeId={journalId}&pageId={pageId}";
        }

        private string BuildGetTaskUrl(int elementId)
        {
            var webBaseUrl = _configuration?["GetTask3:WebBaseUrl"];
            if (string.IsNullOrWhiteSpace(webBaseUrl))
            {
                webBaseUrl = "https://pt-tasks.web.app";
            }
            return $"{webBaseUrl.TrimEnd('/')}/?task={elementId}";
        }

        private ActionResult MapClientException(GetTaskClientException ex)
        {
            if (ex.StatusCode == StatusCodes.Status401Unauthorized)
            {
                return Unauthorized();
            }

            return StatusCode(ex.StatusCode, new
            {
                code = ex.ErrorCode,
                message = ex.ErrorMessage
            });
        }
    }
}
