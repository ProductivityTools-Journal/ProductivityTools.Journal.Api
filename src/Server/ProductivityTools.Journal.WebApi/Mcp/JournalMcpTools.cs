using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Server;
using ProductivityTools.Journal.WebApi.OAuth;
using ProductivityTools.Meetings.CoreObjects;
using ProductivityTools.Meetings.Services;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProductivityTools.Journal.WebApi.Mcp
{
    [McpServerToolType]
    public class JournalMcpTools
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true
        };

        private readonly IPageService _pageService;
        private readonly ITreeService _treeService;
        private readonly IMeetingQueries _meetingQueries;
        private readonly ITreeQueries _treeQueries;
        private readonly IMcpUserContext _userContext;
        private readonly IConfiguration _configuration;

        public JournalMcpTools(
            IPageService pageService,
            ITreeService treeService,
            IMeetingQueries meetingQueries,
            ITreeQueries treeQueries,
            IMcpUserContext userContext,
            IConfiguration configuration)
        {
            _pageService = pageService;
            _treeService = treeService;
            _meetingQueries = meetingQueries;
            _treeQueries = treeQueries;
            _userContext = userContext;
            _configuration = configuration;
        }

        [McpServerTool(Name = "ptjournal_get_tree", ReadOnly = true, Idempotent = true)]
        [Description("Returns the user's PTJournal folder tree hierarchy (with folder IDs, names, inbox names, and child nodes). Call this first to discover journalId values.")]
        public string GetTree(
            [Description("Whether to include archived folders (default: false).")] bool includeArchived = false)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var tree = _treeService.GetTree(_userContext.GetUserEmail(), includeArchived);
            return JsonSerializer.Serialize(tree, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_search_notes", ReadOnly = true, Idempotent = true)]
        [Description("Full-text search across PTJournal notes (diacritic- and case-insensitive). Returns matching note IDs, paths, titles, dates, and text snippets.")]
        public string SearchNotes(
            [Description("Search query (space-separated keywords, all must match).")] string query,
            [Description("Optional folder journalId to restrict search to a subtree.")] int? journalId = null,
            [Description("Number of results to skip for pagination (default: 0).")] int skip = 0,
            [Description("Maximum number of results to return, 1-100 (default: 20).")] int take = 20,
            [Description("Whether to search inside archived folders (default: false).")] bool includeArchived = false)
        {
            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            if (string.IsNullOrWhiteSpace(query))
            {
                throw new ArgumentException("Search query cannot be empty.", nameof(query));
            }

            var clampedTake = Math.Clamp(take <= 0 ? 20 : take, 1, 100);
            var response = _pageService.SearchPages(_userContext.GetUserEmail(), new SearchPagesRequest
            {
                Query = query,
                JournalId = journalId,
                Skip = Math.Max(0, skip),
                Take = clampedTake,
                IncludeArchived = includeArchived
            });

            return JsonSerializer.Serialize(response, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_list_notes", ReadOnly = true, Idempotent = true)]
        [Description("Lists recent notes inside a specific PTJournal folder (optionally including child folders). Returns summaries; use ptjournal_get_note to read full content.")]
        public string ListNotes(
            [Description("Target folder journalId from ptjournal_get_tree.")] int journalId,
            [Description("Whether to include notes from nested subfolders (default: false).")] bool drillDown = false,
            [Description("Maximum number of notes to return, 1-100 (default: 25).")] int limit = 25)
        {
            if (journalId <= 0)
            {
                throw new ArgumentException("Valid journalId is required.", nameof(journalId));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var email = _userContext.GetUserEmail();
            var clampedLimit = Math.Clamp(limit <= 0 ? 25 : limit, 1, 100);
            var pages = _pageService.GetPages(email, journalId, drillDown, fullSync: false)
                .Take(clampedLimit)
                .ToList();

            var journalIds = pages
                .Where(p => p.JournalId.HasValue)
                .Select(p => p.JournalId.Value)
                .Distinct()
                .ToList();
            var paths = journalIds.Count > 0
                ? _treeQueries.GetJournalPaths(journalIds)
                : new Dictionary<int, string>();

            return JsonSerializer.Serialize(new
            {
                journalId,
                count = pages.Count,
                notes = pages.Select(p =>
                {
                    var plain = !string.IsNullOrWhiteSpace(p.PlainText)
                        ? p.PlainText
                        : SlateMarkdownConverter.ExtractPlainText(p.Content);
                    var preview = plain.Length > 240 ? plain.Substring(0, 240).TrimEnd() + "..." : plain;
                    string path = null;
                    if (p.JournalId.HasValue && paths.TryGetValue(p.JournalId.Value, out var resolvedPath))
                    {
                        path = resolvedPath;
                    }

                    return new
                    {
                        pageId = p.PageId,
                        journalId = p.JournalId,
                        path,
                        title = SlateMarkdownConverter.ExtractTitle(p.Content, p.Subject),
                        date = p.Date,
                        pinned = p.Pinned ? (bool?)true : null,
                        preview
                    };
                })
            }, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_get_note", ReadOnly = true, Idempotent = true)]
        [Description("Reads the full content of a PTJournal note by pageId, converted from Slate JSON to clean Markdown.")]
        public string GetNote(
            [Description("The numeric pageId of the note to read.")] int pageId)
        {
            if (pageId <= 0)
            {
                throw new ArgumentException("Valid pageId is required.", nameof(pageId));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeRead);
            var email = _userContext.GetUserEmail();
            var dbPage = _meetingQueries.GetPage(email, pageId);
            if (dbPage == null || dbPage.Deleted)
            {
                throw new KeyNotFoundException($"Note {pageId} was not found.");
            }

            var path = dbPage.JournalId.HasValue
                ? _treeQueries.GetJournalPath(dbPage.JournalId.Value)
                : null;
            var title = SlateMarkdownConverter.ExtractTitle(dbPage.Content, dbPage.Subject);
            var markdown = SlateMarkdownConverter.ToMarkdown(dbPage.Content, dbPage.PlainText);
            var publicUrl = !string.IsNullOrWhiteSpace(dbPage.PublicHash)
                ? BuildPublicUrl(dbPage.PublicHash)
                : null;

            return JsonSerializer.Serialize(new
            {
                pageId = dbPage.PageId,
                journalId = dbPage.JournalId,
                path,
                title,
                date = dbPage.Date,
                pinned = dbPage.Pinned,
                publicUrl,
                markdown
            }, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_create_note", Destructive = false)]
        [Description("Creates a new note in the specified PTJournal folder from a title and Markdown body.")]
        public string CreateNote(
            [Description("Target folder journalId from ptjournal_get_tree.")] int journalId,
            [Description("Note title (stored in the Slate title header and Subject).")] string title,
            [Description("Note body in Markdown (headings, paragraphs, single- and multi-level nested bullet/numbered lists, code blocks, quotes, bold/italic/code/links).")] string markdown = "",
            [Description("Whether to pin the note to the top of the folder (default: false).")] bool pinned = false)
        {
            if (journalId <= 0)
            {
                throw new ArgumentException("Valid journalId is required.", nameof(journalId));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var email = _userContext.GetUserEmail();
            var (slateJson, plainText, resolvedTitle) = SlateMarkdownConverter.FromMarkdown(title, markdown);

            var saved = _pageService.SavePage(email, new Page
            {
                JournalId = journalId,
                Subject = resolvedTitle,
                Content = slateJson,
                ContentType = "Slate",
                PlainText = plainText,
                Pinned = pinned
            });

            var path = saved.JournalId.HasValue
                ? _treeQueries.GetJournalPath(saved.JournalId.Value)
                : null;

            return JsonSerializer.Serialize(new
            {
                pageId = saved.PageId,
                journalId = saved.JournalId,
                path,
                title = resolvedTitle,
                date = saved.Date,
                pinned = saved.Pinned
            }, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_append_to_note", Destructive = false)]
        [Description("Safely appends Markdown blocks to the end of an existing PTJournal note WITHOUT altering existing rich formatting, images, tables, or embedded GetTask chips. Prefer this over ptjournal_update_note when adding new sections.")]
        public string AppendToNote(
            [Description("The numeric pageId of the existing note.")] int pageId,
            [Description("Markdown content to append to the end of the note.")] string markdown)
        {
            if (pageId <= 0)
            {
                throw new ArgumentException("Valid pageId is required.", nameof(pageId));
            }
            if (string.IsNullOrWhiteSpace(markdown))
            {
                throw new ArgumentException("Markdown content to append cannot be empty.", nameof(markdown));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var email = _userContext.GetUserEmail();
            var existing = _meetingQueries.GetPage(email, pageId);
            if (existing == null || existing.Deleted)
            {
                throw new KeyNotFoundException($"Note {pageId} was not found.");
            }

            var existingTitle = SlateMarkdownConverter.ExtractTitle(existing.Content, existing.Subject);
            var (updatedSlateJson, updatedPlainText) = SlateMarkdownConverter.AppendMarkdown(
                existing.Content,
                existingTitle,
                markdown);

            _pageService.UpdatePage(email, new Page
            {
                PageId = existing.PageId,
                JournalId = existing.JournalId,
                Date = existing.Date,
                Subject = existing.Subject,
                Pinned = existing.Pinned,
                Content = updatedSlateJson,
                ContentType = "Slate",
                PlainText = updatedPlainText,
                PublicHash = existing.PublicHash
            });

            return JsonSerializer.Serialize(new
            {
                pageId = existing.PageId,
                journalId = existing.JournalId,
                title = existingTitle,
                updated = true
            }, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_update_note", Destructive = true)]
        [Description("Replaces the full content of an existing PTJournal note from Markdown (optionally updating title, pinned status, or moving to another owned folder). Preserves creation date and public link GUID. Note: replaces existing Slate AST, so prefer ptjournal_append_to_note if the note contains images, tables, or GetTask chips you want to keep.")]
        public string UpdateNote(
            [Description("The numeric pageId of the existing note.")] int pageId,
            [Description("Updated note title.")] string title,
            [Description("Full replacement note body in Markdown.")] string markdown,
            [Description("Optional new pinned status (omit to keep current value).")] bool? pinned = null,
            [Description("Optional new folder journalId to move the note to (omit to keep current folder).")] int? journalId = null)
        {
            if (pageId <= 0)
            {
                throw new ArgumentException("Valid pageId is required.", nameof(pageId));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var email = _userContext.GetUserEmail();
            var existing = _meetingQueries.GetPage(email, pageId);
            if (existing == null || existing.Deleted)
            {
                throw new KeyNotFoundException($"Note {pageId} was not found.");
            }

            var (slateJson, plainText, resolvedTitle) = SlateMarkdownConverter.FromMarkdown(
                string.IsNullOrWhiteSpace(title) ? SlateMarkdownConverter.ExtractTitle(existing.Content, existing.Subject) : title,
                markdown);

            var targetJournalId = journalId ?? existing.JournalId;
            var targetPinned = pinned ?? existing.Pinned;

            _pageService.UpdatePage(email, new Page
            {
                PageId = existing.PageId,
                JournalId = targetJournalId,
                Date = existing.Date,
                Subject = resolvedTitle,
                Pinned = targetPinned,
                Content = slateJson,
                ContentType = "Slate",
                PlainText = plainText,
                PublicHash = existing.PublicHash
            });

            return JsonSerializer.Serialize(new
            {
                pageId = existing.PageId,
                journalId = targetJournalId,
                title = resolvedTitle,
                date = existing.Date,
                pinned = targetPinned,
                updated = true
            }, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_get_public_link", ReadOnly = false, Idempotent = true)]
        [Description("Gets (or creates once if not yet assigned) the stable public share URL for a PTJournal note.")]
        public string GetPublicLink(
            [Description("The numeric pageId of the note.")] int pageId)
        {
            if (pageId <= 0)
            {
                throw new ArgumentException("Valid pageId is required.", nameof(pageId));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var email = _userContext.GetUserEmail();
            var hash = _pageService.GetPublicHash(email, pageId);
            return JsonSerializer.Serialize(new
            {
                pageId,
                publicHash = hash,
                publicUrl = BuildPublicUrl(hash)
            }, JsonOptions);
        }

        [McpServerTool(Name = "ptjournal_create_folder", Destructive = false)]
        [Description("Creates a new child folder under an existing owned PTJournal folder.")]
        public string CreateFolder(
            [Description("Parent folder journalId from ptjournal_get_tree.")] int parentId,
            [Description("Name of the new folder.")] string name)
        {
            if (parentId <= 0)
            {
                throw new ArgumentException("Valid parentId is required.", nameof(parentId));
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Folder name cannot be empty.", nameof(name));
            }

            _userContext.EnsureScope(OAuthConstants.ScopeWrite);
            var newJournalId = _treeService.AddTreeNode(_userContext.GetUserEmail(), parentId, name.Trim());
            return JsonSerializer.Serialize(new
            {
                journalId = newJournalId,
                parentId,
                name = name.Trim()
            }, JsonOptions);
        }

        private string BuildPublicUrl(string publicHash)
        {
            var baseUrl = (_configuration["Journal:PublicBaseUrl"] ?? "https://journal.productivitytools.top").TrimEnd('/');
            return $"{baseUrl}/report/{publicHash}";
        }
    }
}
