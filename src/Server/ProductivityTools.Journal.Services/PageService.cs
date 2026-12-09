using AutoMapper;
using ProductivityTools.Meetings.CoreObjects;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ProductivityTools.Meetings.Services
{
    public class PageService : IPageService
    {
        IMeetingQueries MeetingQueries;
        IJournalCommands MeetingCommand;
        ITreeService TreeService;
        ITreeQueries TreeQueries;
        readonly IMapper Mapper;

        public PageService(IMeetingQueries meetingQueries, IJournalCommands meetingCommands, ITreeService treeService, ITreeQueries treeQueries, IMapper mapper)
        {
            this.MeetingQueries = meetingQueries;
            this.TreeService = treeService;
            this.TreeQueries = treeQueries;
            this.MeetingCommand = meetingCommands;
            this.Mapper = mapper;
        }

        public List<CoreObjects.Page> GetPages(string email, int? treeNodeId, bool drillDown, bool fullSync = false)
        {
            if (treeNodeId.HasValue)
            {
                return GetPagesInternal(email, treeNodeId.Value, drillDown, fullSync);

            }
            else
            {
                if (drillDown)
                {
                    return this.Mapper.Map<List<CoreObjects.Page>>(this.MeetingQueries.GetPages());
                }
                else
                {
                    return new List<CoreObjects.Page>();
                }
            }
        }

        public List<CoreObjects.Page> GetPagesInternal(string email, int treeNodeId, bool drillDown, bool fullSync = false)
        {
            var root = this.TreeQueries.GetRoot();
            var trees = new List<int>();

            if (treeNodeId == root.JournalId)
            {
                if (drillDown)
                {
                    trees.AddRange(this.TreeService.GetFlatChildsId(email, root.JournalId));
                }
            }
            else
            {
                if (!this.TreeQueries.ValidateOnershipCall(email, new[] { treeNodeId }))
                {
                    throw new UnauthorizedAccessException();
                }
                trees.Add(treeNodeId);

                if (drillDown)
                {
                    trees.AddRange(this.TreeQueries.GetFlatChildsIdPublic(treeNodeId));
                }
            }

            var dbResult = this.MeetingQueries.GetPagesForVerifiedJournals(trees, fullSync);
            var result = this.Mapper.Map<List<CoreObjects.Page>>(dbResult);
            return result;
        }

        public CoreObjects.Page SavePage(string email, CoreObjects.Page page)
        {
            if (page == null)
            {
                throw new ArgumentException("Page is required.", nameof(page));
            }

            if (!page.JournalId.HasValue || page.JournalId.Value <= 0)
            {
                throw new ArgumentException("Valid JournalId is required.", nameof(page));
            }

            Database.Objects.Page existingPage = null;
            int[] journalIdsToVerify;
            if (page.PageId.HasValue)
            {
                if (page.PageId.Value <= 0)
                {
                    throw new ArgumentException("Valid PageId is required when updating an existing page.", nameof(page));
                }

                existingPage = this.MeetingQueries.GetPageById(page.PageId.Value);
                if (existingPage == null || existingPage.Deleted)
                {
                    throw new KeyNotFoundException($"Page {page.PageId.Value} not found.");
                }

                if (!existingPage.JournalId.HasValue)
                {
                    throw new UnauthorizedAccessException();
                }

                journalIdsToVerify = existingPage.JournalId.Value == page.JournalId.Value
                    ? new[] { existingPage.JournalId.Value }
                    : new[] { existingPage.JournalId.Value, page.JournalId.Value };
            }
            else
            {
                journalIdsToVerify = new[] { page.JournalId.Value };
            }

            if (!this.TreeQueries.ValidateOnershipCall(email, journalIdsToVerify))
            {
                throw new UnauthorizedAccessException();
            }

            var dbPage = this.Mapper.Map<Database.Objects.Page>(page);
            if (existingPage != null)
            {
                dbPage.PublicHash = existingPage.PublicHash;
            }
            var savedPage = this.MeetingCommand.Save(dbPage);
            return this.Mapper.Map<CoreObjects.Page>(savedPage);
        }

        public void UpdatePage(string email, CoreObjects.Page page)
        {
            if (page == null)
            {
                throw new ArgumentException("Page is required.", nameof(page));
            }

            if (!page.PageId.HasValue || page.PageId.Value <= 0)
            {
                throw new ArgumentException("Valid PageId is required.", nameof(page));
            }

            if (!page.JournalId.HasValue || page.JournalId.Value <= 0)
            {
                throw new ArgumentException("Valid JournalId is required.", nameof(page));
            }

            var existingPage = this.MeetingQueries.GetPageById(page.PageId.Value);
            if (existingPage == null || existingPage.Deleted)
            {
                throw new KeyNotFoundException($"Page {page.PageId.Value} not found.");
            }

            if (!existingPage.JournalId.HasValue)
            {
                throw new UnauthorizedAccessException();
            }

            var journalIdsToVerify = existingPage.JournalId.Value == page.JournalId.Value
                ? new[] { existingPage.JournalId.Value }
                : new[] { existingPage.JournalId.Value, page.JournalId.Value };

            if (!this.TreeQueries.ValidateOnershipCall(email, journalIdsToVerify))
            {
                throw new UnauthorizedAccessException();
            }

            var dbPage = this.Mapper.Map<Database.Objects.Page>(page);
            dbPage.PublicHash = existingPage.PublicHash;
            this.MeetingCommand.Update(dbPage);
        }

        public void DeletePage(string email, int meetingId)
        {
            var meeting = this.MeetingQueries.GetPage(email, meetingId);
            if (meeting == null)
            {
                return;
            }

            this.MeetingCommand.Delete(meeting);
        }

        public string GetPublicHash(string email, int pageId)
        {
            var page = this.MeetingQueries.GetPage(email, pageId);
            if (!string.IsNullOrEmpty(page.PublicHash))
            {
                return page.PublicHash;
            }
            var hash = Guid.NewGuid().ToString("N");
            page.PublicHash = hash;
            this.MeetingCommand.Update(page);
            return hash;
        }

        public CoreObjects.Page GetPublicPage(string publicHash)
        {
            var dbPage = this.MeetingQueries.GetPageByPublicHash(publicHash);
            if (dbPage == null)
            {
                return null;
            }
            var result = this.Mapper.Map<CoreObjects.Page>(dbPage);
            if (dbPage.JournalId.HasValue)
            {
                result.Path = this.TreeQueries.GetJournalPath(dbPage.JournalId.Value);
            }
            return result;
        }

        public List<CoreObjects.Page> GetPublicPages(string publicHash)
        {
            var rootJournal = this.TreeQueries.GetJournalByPublicHash(publicHash);
            if (rootJournal == null)
            {
                return new List<CoreObjects.Page>();
            }

            var journalIds = new List<int>() { rootJournal.JournalId };
            journalIds.AddRange(this.TreeQueries.GetFlatChildsIdPublic(rootJournal.JournalId));

            var journalPaths = this.TreeQueries.GetJournalPaths(journalIds);
            var dbPages = this.MeetingQueries.GetPagesByJournalIds(journalIds);
            var result = this.Mapper.Map<List<CoreObjects.Page>>(dbPages);
            foreach (var page in result)
            {
                if (page.JournalId.HasValue && journalPaths.TryGetValue(page.JournalId.Value, out var path))
                {
                    page.Path = path;
                }
            }
            return result;
        }

        public SearchPagesResponse SearchPages(string email, SearchPagesRequest request)
        {
            var rawQuery = (request?.Query ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(rawQuery))
            {
                return new SearchPagesResponse();
            }

            var tokens = rawQuery
                .Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();

            if (tokens.Count == 0)
            {
                return new SearchPagesResponse();
            }

            int take = request.Take <= 0 ? 30 : Math.Min(request.Take, 100);
            int skip = Math.Max(0, request.Skip);
            bool includeArchived = request.IncludeArchived;

            var root = this.TreeQueries.GetRoot();
            var allowedJournalIds = new List<int>();

            if (request.JournalId.HasValue && request.JournalId.Value != root.JournalId)
            {
                if (!this.TreeQueries.ValidateOnershipCall(email, new[] { request.JournalId.Value }))
                {
                    throw new UnauthorizedAccessException();
                }

                allowedJournalIds.Add(request.JournalId.Value);
                allowedJournalIds.AddRange(this.TreeQueries.GetFlatChildsIdPublic(request.JournalId.Value, includeArchived));
            }
            else
            {
                var userJournals = this.TreeQueries.GetUserJournals(email, includeArchived);
                allowedJournalIds = userJournals
                    .Where(x => x.JournalId != root.JournalId)
                    .Select(x => x.JournalId)
                    .Distinct()
                    .ToList();
            }

            allowedJournalIds = allowedJournalIds.Distinct().ToList();
            if (allowedJournalIds.Count == 0)
            {
                return new SearchPagesResponse();
            }

            var (dbItems, totalCount) = this.MeetingQueries.SearchPages(allowedJournalIds, tokens, skip, take);
            if (dbItems == null || dbItems.Count == 0)
            {
                return new SearchPagesResponse
                {
                    Items = new List<SearchPageResult>(),
                    TotalCount = totalCount,
                    HasMore = false
                };
            }

            var matchedJournalIds = dbItems
                .Where(x => x.JournalId.HasValue)
                .Select(x => x.JournalId.Value)
                .Distinct()
                .ToList();
            var journalPaths = this.TreeQueries.GetJournalPaths(matchedJournalIds);
            var normalizedTokens = tokens.Select(NormalizeForSearch).Where(t => t.Length > 0).ToList();

            var items = new List<SearchPageResult>(dbItems.Count);
            foreach (var page in dbItems)
            {
                if (!page.PageId.HasValue)
                {
                    continue;
                }

                var fullText = !string.IsNullOrWhiteSpace(page.PlainText)
                    ? page.PlainText
                    : ExtractPlainTextFromContent(page.Content);

                var (title, bodyText) = SplitTitleAndBody(fullText, page.Subject);
                var (snippet, matchCount) = BuildSnippetAndMatchCount(fullText, bodyText, page.Subject, normalizedTokens);

                string path = null;
                if (page.JournalId.HasValue && journalPaths.TryGetValue(page.JournalId.Value, out var resolvedPath))
                {
                    path = resolvedPath;
                }

                items.Add(new SearchPageResult
                {
                    PageId = page.PageId.Value,
                    JournalId = page.JournalId,
                    Path = path,
                    Subject = page.Subject,
                    Title = title,
                    Date = page.Date,
                    Pinned = page.Pinned,
                    Snippet = snippet,
                    MatchCount = matchCount
                });
            }

            return new SearchPagesResponse
            {
                Items = items,
                TotalCount = totalCount,
                HasMore = (skip + items.Count) < totalCount
            };
        }

        private static string NormalizeForSearch(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(input.Length);
            foreach (var ch in input)
            {
                sb.Append(NormalizeChar(ch));
            }
            return sb.ToString();
        }

        private static char NormalizeChar(char ch)
        {
            var lower = char.ToLowerInvariant(ch);
            if (lower == 'ł')
            {
                return 'l';
            }

            var decomposed = lower.ToString().Normalize(NormalizationForm.FormD);
            foreach (var d in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark)
                {
                    return d;
                }
            }
            return lower;
        }

        private static string ExtractPlainTextFromContent(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return string.Empty;
            }

            var trimmed = content.Trim();
            if (!(trimmed.StartsWith("[") || trimmed.StartsWith("{")))
            {
                return trimmed;
            }

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var sb = new StringBuilder();
                CollectSlateText(doc.RootElement, sb);
                return sb.ToString().Trim();
            }
            catch
            {
                return trimmed;
            }
        }

        private static void CollectSlateText(JsonElement element, StringBuilder sb)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    CollectSlateText(item, sb);
                    if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
                    {
                        sb.Append('\n');
                    }
                }
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                {
                    sb.Append(textProp.GetString());
                }
                if (element.TryGetProperty("children", out var childrenProp) && childrenProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in childrenProp.EnumerateArray())
                    {
                        CollectSlateText(child, sb);
                    }
                }
            }
        }

        private static (string Title, string Body) SplitTitleAndBody(string fullText, string subject)
        {
            string firstLine = string.Empty;
            string restBody = string.Empty;

            if (!string.IsNullOrWhiteSpace(fullText))
            {
                var lines = fullText.Replace("\r\n", "\n").Split('\n');
                int firstIdx = -1;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(lines[i]))
                    {
                        firstIdx = i;
                        break;
                    }
                }

                if (firstIdx >= 0)
                {
                    firstLine = lines[firstIdx].Trim();
                    if (firstIdx + 1 < lines.Length)
                    {
                        restBody = string.Join("\n", lines.Skip(firstIdx + 1)).Trim();
                    }
                }
            }

            var cleanSubject = !string.IsNullOrWhiteSpace(subject) && !string.Equals(subject.Trim(), "Page", StringComparison.OrdinalIgnoreCase)
                ? subject.Trim()
                : string.Empty;

            var title = firstLine;
            if (string.IsNullOrWhiteSpace(title) ||
                string.Equals(title, "Page", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(title, "Title", StringComparison.OrdinalIgnoreCase))
            {
                title = !string.IsNullOrWhiteSpace(cleanSubject)
                    ? cleanSubject
                    : (!string.IsNullOrWhiteSpace(firstLine) ? firstLine : "Notatka bez tytułu");
            }

            return (title, restBody);
        }

        private static (string Snippet, int MatchCount) BuildSnippetAndMatchCount(
            string fullText,
            string bodyText,
            string subject,
            List<string> normalizedTokens)
        {
            var searchableCombined = string.IsNullOrWhiteSpace(fullText)
                ? (subject ?? string.Empty)
                : fullText;

            var normalizedCombined = NormalizeForSearch(searchableCombined);
            int totalMatches = 0;
            foreach (var token in normalizedTokens)
            {
                int pos = 0;
                while (pos < normalizedCombined.Length)
                {
                    int found = normalizedCombined.IndexOf(token, pos, StringComparison.Ordinal);
                    if (found < 0) break;
                    totalMatches++;
                    pos = found + token.Length;
                }
            }

            // Prefer locating snippet inside bodyText if any token matches there; otherwise use fullText.
            string source = !string.IsNullOrWhiteSpace(bodyText) ? bodyText : searchableCombined;
            var collapsed = CollapseWhitespace(source);
            var normalizedSource = NormalizeForSearch(collapsed);

            int bestIndex = -1;
            int bestTokenLen = 0;
            foreach (var token in normalizedTokens)
            {
                int idx = normalizedSource.IndexOf(token, StringComparison.Ordinal);
                if (idx >= 0 && (bestIndex < 0 || idx < bestIndex))
                {
                    bestIndex = idx;
                    bestTokenLen = token.Length;
                }
            }

            if (bestIndex < 0 && !string.IsNullOrWhiteSpace(bodyText) && !string.IsNullOrWhiteSpace(fullText))
            {
                collapsed = CollapseWhitespace(fullText);
                normalizedSource = NormalizeForSearch(collapsed);
                foreach (var token in normalizedTokens)
                {
                    int idx = normalizedSource.IndexOf(token, StringComparison.Ordinal);
                    if (idx >= 0 && (bestIndex < 0 || idx < bestIndex))
                    {
                        bestIndex = idx;
                        bestTokenLen = token.Length;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(collapsed))
            {
                return (string.Empty, Math.Max(totalMatches, 1));
            }

            const int windowRadius = 115;
            if (bestIndex < 0)
            {
                var head = collapsed.Length <= 240 ? collapsed : collapsed.Substring(0, 240).TrimEnd() + "…";
                return (head, Math.Max(totalMatches, 1));
            }

            int start = Math.Max(0, bestIndex - windowRadius);
            int end = Math.Min(collapsed.Length, bestIndex + bestTokenLen + windowRadius);

            // Snap to word boundaries where reasonable
            if (start > 0)
            {
                int nextSpace = collapsed.IndexOf(' ', start, Math.Min(20, bestIndex - start));
                if (nextSpace > start && nextSpace < bestIndex)
                {
                    start = nextSpace + 1;
                }
            }
            if (end < collapsed.Length)
            {
                int prevSpace = collapsed.LastIndexOf(' ', end - 1, Math.Min(20, end - (bestIndex + bestTokenLen)));
                if (prevSpace > bestIndex + bestTokenLen)
                {
                    end = prevSpace;
                }
            }

            var prefix = start > 0 ? "…" : string.Empty;
            var suffix = end < collapsed.Length ? "…" : string.Empty;
            var snippet = prefix + collapsed.Substring(start, end - start).Trim() + suffix;

            return (snippet, Math.Max(totalMatches, 1));
        }

        private static string CollapseWhitespace(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            bool lastWasSpace = false;
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!lastWasSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    lastWasSpace = false;
                }
            }
            return sb.ToString().Trim();
        }
    }
}
