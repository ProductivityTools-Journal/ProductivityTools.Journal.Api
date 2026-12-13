using AutoMapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ProductivityTools.Journal.WebApi.Mcp;
using ProductivityTools.Meetings.CoreObjects;
using ProductivityTools.Meetings.Services;
using ProductivityTools.Meetings.WebApi.AutoMapper;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ProductivityTools.Meetings.WebApi.Tests
{
    [TestClass]
    public class McpServerTests
    {
        private static readonly IMapper Mapper = new MapperConfiguration(cfg =>
        {
            cfg.AddMaps(typeof(PageProfile).Assembly, typeof(TreeService).Assembly);
        }).CreateMapper();

        [TestMethod]
        public void SlateMarkdownConverter_RoundTripsRichMarkdown_AndExtractsPlainText()
        {
            var markdown = """
                ## Agenda

                - Punkt **pierwszy** z `kodem`
                - Punkt z [linkiem](https://journal.productivitytools.top)

                1. Krok jeden
                2. Krok dwa

                > Ważny cytat

                ```
                Console.WriteLine("Hi");
                ```
                """;

            var (slateJson, plainText, resolvedTitle) = SlateMarkdownConverter.FromMarkdown("Spotkanie Tygodniowe", markdown);

            Assert.AreEqual("Spotkanie Tygodniowe", resolvedTitle);
            Assert.IsTrue(slateJson.Contains("\"type\":\"title\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"h2\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"ul\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"ol\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"code_block\""));
            Assert.IsTrue(slateJson.Contains("\"type\":\"a\""));
            Assert.IsTrue(plainText.Contains("Spotkanie Tygodniowe"));
            Assert.IsTrue(plainText.Contains("Punkt pierwszy z kodem"));

            var backToMd = SlateMarkdownConverter.ToMarkdown(slateJson);
            Assert.IsTrue(backToMd.Contains("# Spotkanie Tygodniowe"));
            Assert.IsTrue(backToMd.Contains("## Agenda"));
            Assert.IsTrue(backToMd.Contains("**pierwszy**"));
            Assert.IsTrue(backToMd.Contains("[linkiem](https://journal.productivitytools.top)"));
            Assert.IsTrue(backToMd.Contains("Console.WriteLine(\"Hi\");"));
        }

        [TestMethod]
        public void SlateMarkdownConverter_AppendMarkdown_PreservesExistingRichNodes()
        {
            var existingSlate = """
                [
                  {"type":"title","children":[{"text":"Notatka z obrazkiem"}]},
                  {"type":"img","url":"https://img.example.com/1.png","children":[{"text":""}]},
                  {"type":"p","children":[{"text":"Zadanie: "},{"type":"gettask_task","getTaskId":42,"getTaskTitle":"Kup mleko","getTaskUrl":"https://pt-tasks.web.app/?task=42","children":[{"text":"Kup mleko"}]}]}
                ]
                """;

            var (updatedSlate, updatedPlainText) = SlateMarkdownConverter.AppendMarkdown(
                existingSlate,
                "Notatka z obrazkiem",
                "## Dopisana sekcja\n- Nowy wpis");

            Assert.IsTrue(updatedSlate.Contains("https://img.example.com/1.png"));
            Assert.IsTrue(updatedSlate.Contains("\"type\":\"gettask_task\""));
            Assert.IsTrue(updatedSlate.Contains("Dopisana sekcja"));
            Assert.IsTrue(updatedPlainText.Contains("Nowy wpis"));

            var md = SlateMarkdownConverter.ToMarkdown(updatedSlate);
            Assert.IsTrue(md.Contains("![image](https://img.example.com/1.png)"));
            Assert.IsTrue(md.Contains("GetTask #42: Kup mleko"));
            Assert.IsTrue(md.Contains("## Dopisana sekcja"));
            Assert.IsTrue(md.Contains("- Nowy wpis"));
        }

        [TestMethod]
        public void SlateMarkdownConverter_NestedLists_ParsesMultiLevelAndMixedLists_AndRoundTrips()
        {
            var markdown = """
                - level 1
                   - level 2a
                      - level 3
                   - level 2b
                - level 1b
                	- tab nested

                1. Krok pierwszy
                   - Podpunkt A
                   - Podpunkt B
                2. Krok drugi
                   1. Podkrok 2.1
                """;

            var (slateJson, plainText, resolvedTitle) = SlateMarkdownConverter.FromMarkdown("Lista zagnieżdżona", markdown);
            Assert.AreEqual("Lista zagnieżdżona", resolvedTitle);
            Assert.IsTrue(plainText.Contains("level 1"));
            Assert.IsTrue(plainText.Contains("level 2a"));
            Assert.IsTrue(plainText.Contains("level 3"));
            Assert.IsTrue(plainText.Contains("Podkrok 2.1"));

            using (var doc = JsonDocument.Parse(slateJson))
            {
                var root = doc.RootElement;
                // [0] = title, [1] = ul, [2] = ol
                Assert.AreEqual(3, root.GetArrayLength());
                Assert.AreEqual("title", root[0].GetProperty("type").GetString());

                // Verify Plate structure: ul -> li -> [lic, ul -> li -> [lic, ul -> li -> [lic]]]
                var ul = root[1];
                Assert.AreEqual("ul", ul.GetProperty("type").GetString());
                var topItems = ul.GetProperty("children");
                Assert.AreEqual(2, topItems.GetArrayLength());

                var firstLi = topItems[0];
                Assert.AreEqual("li", firstLi.GetProperty("type").GetString());
                Assert.AreEqual("lic", firstLi.GetProperty("children")[0].GetProperty("type").GetString());
                Assert.AreEqual("level 1", firstLi.GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                var level2Ul = firstLi.GetProperty("children")[1];
                Assert.AreEqual("ul", level2Ul.GetProperty("type").GetString());
                Assert.AreEqual(2, level2Ul.GetProperty("children").GetArrayLength());

                var level2aLi = level2Ul.GetProperty("children")[0];
                Assert.AreEqual("level 2a", level2aLi.GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                var level3Ul = level2aLi.GetProperty("children")[1];
                Assert.AreEqual("ul", level3Ul.GetProperty("type").GetString());
                Assert.AreEqual("level 3", level3Ul.GetProperty("children")[0].GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                var level2bLi = level2Ul.GetProperty("children")[1];
                Assert.AreEqual("level 2b", level2bLi.GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                var secondLi = topItems[1];
                Assert.AreEqual("level 1b", secondLi.GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());
                var tabSubUl = secondLi.GetProperty("children")[1];
                Assert.AreEqual("ul", tabSubUl.GetProperty("type").GetString());
                Assert.AreEqual("tab nested", tabSubUl.GetProperty("children")[0].GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());

                // Verify mixed ol -> li -> [lic, ul] and ol -> li -> [lic, ol]
                var ol = root[2];
                Assert.AreEqual("ol", ol.GetProperty("type").GetString());
                Assert.AreEqual(2, ol.GetProperty("children").GetArrayLength());

                var step1NestedUl = ol.GetProperty("children")[0].GetProperty("children")[1];
                Assert.AreEqual("ul", step1NestedUl.GetProperty("type").GetString());
                Assert.AreEqual(2, step1NestedUl.GetProperty("children").GetArrayLength());

                var step2NestedOl = ol.GetProperty("children")[1].GetProperty("children")[1];
                Assert.AreEqual("ol", step2NestedOl.GetProperty("type").GetString());
                Assert.AreEqual("Podkrok 2.1", step2NestedOl.GetProperty("children")[0].GetProperty("children")[0].GetProperty("children")[0].GetProperty("text").GetString());
            }

            // Round-trip back to Markdown preserves nesting levels
            var renderedMd = SlateMarkdownConverter.ToMarkdown(slateJson);
            var expectedLines = new[]
            {
                "# Lista zagnieżdżona",
                "- level 1",
                "  - level 2a",
                "    - level 3",
                "  - level 2b",
                "- level 1b",
                "  - tab nested",
                "1. Krok pierwszy",
                "  - Podpunkt A",
                "  - Podpunkt B",
                "2. Krok drugi",
                "  1. Podkrok 2.1"
            };
            foreach (var expected in expectedLines)
            {
                Assert.IsTrue(renderedMd.Contains(expected), $"Expected Markdown to contain '{expected}', got:\n{renderedMd}");
            }

            // Second round-trip is identical
            var (roundTrippedSlate, _, _) = SlateMarkdownConverter.FromMarkdown(null, renderedMd);
            Assert.AreEqual(renderedMd, SlateMarkdownConverter.ToMarkdown(roundTrippedSlate));
        }

        [TestMethod]
        public void HttpContextMcpUserContext_ResolvesAuthenticatedEmail_AndAnonymousFallback()
        {
            var configAllow = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Mcp:AllowAnonymous"] = "true",
                    ["Mcp:DefaultUserEmail"] = "pwujczyk@gmail.com"
                })
                .Build();

            var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
            var ctx = new HttpContextMcpUserContext(accessor, configAllow);
            Assert.AreEqual("pwujczyk@gmail.com", ctx.GetUserEmail());

            // When authenticated, claim always wins over default email
            accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", "other@example.com")
            }, "TestAuth"));
            Assert.AreEqual("other@example.com", ctx.GetUserEmail());

            // When anonymous is disabled and unauthenticated, throws UnauthorizedAccessException
            var configStrict = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Mcp:AllowAnonymous"] = "false",
                    ["Mcp:DefaultUserEmail"] = "pwujczyk@gmail.com"
                })
                .Build();
            accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
            var strictCtx = new HttpContextMcpUserContext(accessor, configStrict);
            Assert.ThrowsException<UnauthorizedAccessException>(() => strictCtx.GetUserEmail());
        }

        [TestMethod]
        public void JournalMcpTools_FullWorkflow_WorksAndPreservesPublicHash()
        {
            var env = CreateTestEnvironment();
            var tools = env.Tools;

            // 1. Get tree (returned directly from ITreeService.GetTree)
            var treeJson = tools.GetTree();
            using (var treeDoc = JsonDocument.Parse(treeJson))
            {
                var nodes = treeDoc.RootElement.GetProperty("nodes");
                Assert.AreEqual(1, nodes.GetArrayLength());
                Assert.AreEqual("Praca", nodes[0].GetProperty("name").GetString());
                Assert.AreEqual("Quick Inbox", nodes[0].GetProperty("inboxName").GetString());
            }

            // 2. Create note
            var createdJson = tools.CreateNote(2, "Plan MCP", "## Krok 1\n- Zbudować serwer", pinned: true);
            int createdPageId;
            using (var doc = JsonDocument.Parse(createdJson))
            {
                createdPageId = doc.RootElement.GetProperty("pageId").GetInt32();
                Assert.AreEqual("Plan MCP", doc.RootElement.GetProperty("title").GetString());
                Assert.IsTrue(doc.RootElement.GetProperty("pinned").GetBoolean());
            }

            // 3. Generate public link
            var linkJson = tools.GetPublicLink(createdPageId);
            string publicHash;
            using (var doc = JsonDocument.Parse(linkJson))
            {
                publicHash = doc.RootElement.GetProperty("publicHash").GetString()!;
                Assert.AreEqual($"https://journal.productivitytools.top/report/{publicHash}", doc.RootElement.GetProperty("publicUrl").GetString());
            }

            // 4. Append to note and confirm publicHash is preserved
            tools.AppendToNote(createdPageId, "## Krok 2\n- Dodać OAuth 2.1");
            var readJson = tools.GetNote(createdPageId);
            using (var doc = JsonDocument.Parse(readJson))
            {
                var md = doc.RootElement.GetProperty("markdown").GetString()!;
                Assert.IsTrue(md.Contains("# Plan MCP"));
                Assert.IsTrue(md.Contains("## Krok 1"));
                Assert.IsTrue(md.Contains("## Krok 2"));
                Assert.IsTrue(md.Contains("Dodać OAuth 2.1"));
                Assert.AreEqual($"https://journal.productivitytools.top/report/{publicHash}", doc.RootElement.GetProperty("publicUrl").GetString());
            }

            // 5. Update note and verify publicHash still preserved
            tools.UpdateNote(createdPageId, "Plan MCP v2", "Zaktualizowana treść");
            var afterUpdateJson = tools.GetNote(createdPageId);
            using (var doc = JsonDocument.Parse(afterUpdateJson))
            {
                Assert.AreEqual("Plan MCP v2", doc.RootElement.GetProperty("title").GetString());
                Assert.IsTrue(doc.RootElement.GetProperty("markdown").GetString()!.Contains("Zaktualizowana treść"));
                Assert.AreEqual($"https://journal.productivitytools.top/report/{publicHash}", doc.RootElement.GetProperty("publicUrl").GetString());
            }

            // 6. Search & list
            var searchJson = tools.SearchNotes("Zaktualizowana");
            using (var doc = JsonDocument.Parse(searchJson))
            {
                Assert.AreEqual(1, doc.RootElement.GetProperty("totalCount").GetInt32());
                Assert.AreEqual(createdPageId, doc.RootElement.GetProperty("items")[0].GetProperty("pageId").GetInt32());
            }

            var listJson = tools.ListNotes(2);
            using (var doc = JsonDocument.Parse(listJson))
            {
                Assert.IsTrue(doc.RootElement.GetProperty("count").GetInt32() >= 1);
            }

            // 7. Create folder
            var folderJson = tools.CreateFolder(2, "MCP Subfolder");
            using (var doc = JsonDocument.Parse(folderJson))
            {
                Assert.IsTrue(doc.RootElement.GetProperty("journalId").GetInt32() > 0);
                Assert.AreEqual("MCP Subfolder", doc.RootElement.GetProperty("name").GetString());
            }
        }

        [TestMethod]
        public async Task StreamableHttpMcpEndpoint_HandlesInitializeListToolsAndToolCall()
        {
            var env = CreateTestEnvironment();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<IConfiguration>(env.Configuration);
            builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
            builder.Services.AddSingleton<IMeetingQueries>(env.MeetingQueries);
            builder.Services.AddSingleton<IJournalCommands>(env.JournalCommands);
            builder.Services.AddSingleton<ITreeQueries>(env.TreeQueries);
            builder.Services.AddSingleton<ITreeCommands>(env.TreeCommands);
            builder.Services.AddSingleton<IPageService>(env.PageService);
            builder.Services.AddSingleton<ITreeService>(env.TreeService);
            builder.Services.AddScoped<IMcpUserContext, HttpContextMcpUserContext>();

            builder.Services
                .AddMcpServer(options =>
                {
                    options.ServerInfo = new Implementation
                    {
                        Name = "PTJournal",
                        Version = "1.0.0"
                    };
                })
                .WithHttpTransport(options =>
                {
                    options.Stateless = true;
                })
                .WithToolsFromAssembly(typeof(JournalMcpTools).Assembly);

            var app = builder.Build();
            app.MapMcp("/mcp");
            await app.StartAsync();

            try
            {
                var address = app.Services
                    .GetRequiredService<IServer>()
                    .Features
                    .Get<IServerAddressesFeature>()!
                    .Addresses
                    .First();

                using var client = new HttpClient { BaseAddress = new Uri(address) };

                // 1. initialize
                var initJson = await SendMcpRequestAsync(client, new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "initialize",
                    @params = new
                    {
                        protocolVersion = "2025-03-26",
                        capabilities = new { },
                        clientInfo = new { name = "test-client", version = "1.0.0" }
                    }
                });

                using (var doc = JsonDocument.Parse(initJson))
                {
                    var serverName = doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString();
                    Assert.AreEqual("PTJournal", serverName);
                }

                // 2. tools/list
                var toolsJson = await SendMcpRequestAsync(client, new
                {
                    jsonrpc = "2.0",
                    id = 2,
                    method = "tools/list",
                    @params = new { }
                });

                using (var doc = JsonDocument.Parse(toolsJson))
                {
                    var toolNames = doc.RootElement
                        .GetProperty("result")
                        .GetProperty("tools")
                        .EnumerateArray()
                        .Select(t => t.GetProperty("name").GetString())
                        .ToList();

                    CollectionAssert.Contains(toolNames, "ptjournal_get_tree");
                    CollectionAssert.Contains(toolNames, "ptjournal_search_notes");
                    CollectionAssert.Contains(toolNames, "ptjournal_list_notes");
                    CollectionAssert.Contains(toolNames, "ptjournal_get_note");
                    CollectionAssert.Contains(toolNames, "ptjournal_create_note");
                    CollectionAssert.Contains(toolNames, "ptjournal_append_to_note");
                    CollectionAssert.Contains(toolNames, "ptjournal_update_note");
                    CollectionAssert.Contains(toolNames, "ptjournal_get_public_link");
                    CollectionAssert.Contains(toolNames, "ptjournal_create_folder");
                }

                // 3. tools/call (ptjournal_create_note)
                var callJson = await SendMcpRequestAsync(client, new
                {
                    jsonrpc = "2.0",
                    id = 3,
                    method = "tools/call",
                    @params = new
                    {
                        name = "ptjournal_create_note",
                        arguments = new
                        {
                            journalId = 2,
                            title = "Notatka z HTTP MCP",
                            markdown = "Treść utworzona przez Streamable HTTP"
                        }
                    }
                });

                using (var doc = JsonDocument.Parse(callJson))
                {
                    var contentText = doc.RootElement
                        .GetProperty("result")
                        .GetProperty("content")[0]
                        .GetProperty("text")
                        .GetString()!;

                    Assert.IsTrue(contentText.Contains("Notatka z HTTP MCP"));
                }
            }
            finally
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
        }

        private static async Task<string> SendMcpRequestAsync(HttpClient client, object payload)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using var resp = await client.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, $"MCP request failed with {resp.StatusCode}: {body}");

            var mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var dataLine = body
                    .Split('\n')
                    .Select(l => l.Trim())
                    .FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal));
                Assert.IsNotNull(dataLine, $"Expected SSE data line in response: {body}");
                return dataLine.Substring("data:".Length).Trim();
            }

            return body;
        }

        private static McpTestEnvironment CreateTestEnvironment()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Journal:PublicBaseUrl"] = "https://journal.productivitytools.top",
                    ["Mcp:AllowAnonymous"] = "true",
                    ["Mcp:DefaultUserEmail"] = "pwujczyk@gmail.com"
                })
                .Build();

            var treeQueries = new InMemoryTreeQueries();
            var treeCommands = new InMemoryTreeCommands(treeQueries.Journals);
            var meetingQueries = new InMemoryMeetingQueries();
            var journalCommands = new InMemoryJournalCommands(meetingQueries.Pages);
            var permissionCommands = new InMemoryPermissionCommands();

            var treeService = new TreeService(treeQueries, treeCommands, journalCommands, permissionCommands, meetingQueries, Mapper);
            var pageService = new PageService(meetingQueries, journalCommands, treeService, treeQueries, Mapper);
            var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
            var userContext = new HttpContextMcpUserContext(accessor, config);
            var tools = new JournalMcpTools(pageService, treeService, meetingQueries, treeQueries, userContext, config);

            return new McpTestEnvironment(config, meetingQueries, journalCommands, treeQueries, treeCommands, pageService, treeService, tools);
        }

        private sealed record McpTestEnvironment(
            IConfiguration Configuration,
            InMemoryMeetingQueries MeetingQueries,
            InMemoryJournalCommands JournalCommands,
            InMemoryTreeQueries TreeQueries,
            InMemoryTreeCommands TreeCommands,
            IPageService PageService,
            ITreeService TreeService,
            JournalMcpTools Tools);

        private sealed class InMemoryMeetingQueries : IMeetingQueries
        {
            public List<Database.Objects.Page> Pages { get; } = new();

            public List<Database.Objects.Page> GetPages() => Pages;
            public List<Database.Objects.Page> GetPages(string email, List<int> treeNodeId) => Pages;
            public List<Database.Objects.Page> GetPagesForVerifiedJournals(List<int> treeNodeId, bool fullSync = false)
                => Pages.Where(p => !p.Deleted && p.JournalId.HasValue && treeNodeId.Contains(p.JournalId.Value)).ToList();
            public Database.Objects.Page GetPage(string email, int id)
                => Pages.SingleOrDefault(p => p.PageId == id)!;
            public Database.Objects.Page GetPageById(int id)
                => Pages.SingleOrDefault(p => p.PageId == id)!;
            public Database.Objects.Page GetPageByPublicHash(string publicHash)
                => Pages.SingleOrDefault(p => !p.Deleted && p.PublicHash == publicHash)!;
            public List<Database.Objects.Page> GetPagesByJournalIds(List<int> journalIds)
                => Pages.Where(p => !p.Deleted && p.JournalId.HasValue && journalIds.Contains(p.JournalId.Value)).ToList();
            public List<Database.Objects.Page> GetPagesWithoutPlainText(int count = 1000) => new();
            public string GetServerName() => "TEST\\SQL2022";

            public (List<Database.Objects.Page> Items, int TotalCount) SearchPages(
                List<int> verifiedJournalIds,
                List<string> tokens,
                int skip,
                int take)
            {
                var matched = Pages
                    .Where(p => !p.Deleted && p.JournalId.HasValue && verifiedJournalIds.Contains(p.JournalId.Value))
                    .Where(p => tokens.All(t =>
                        (p.PlainText ?? string.Empty).Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        (p.Subject ?? string.Empty).Contains(t, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                return (matched.Skip(skip).Take(take).ToList(), matched.Count);
            }
        }

        private sealed class InMemoryJournalCommands : IJournalCommands
        {
            private readonly List<Database.Objects.Page> _pages;
            private int _nextId = 100;

            public InMemoryJournalCommands(List<Database.Objects.Page> pages) => _pages = pages;

            public Database.Objects.Page Save(Database.Objects.Page meeting)
            {
                if (meeting.PageId == null)
                {
                    meeting.PageId = _nextId++;
                    _pages.Add(meeting);
                }
                else
                {
                    Update(meeting);
                }
                return meeting;
            }

            public void Update(Database.Objects.Page meeting)
            {
                var idx = _pages.FindIndex(p => p.PageId == meeting.PageId);
                if (idx >= 0) _pages[idx] = meeting;
            }

            public void Delete(Database.Objects.Page meeting) => _pages.RemoveAll(p => p.PageId == meeting.PageId);
            public int Delete(IEnumerable<int> treeIds) => 0;
        }

        private sealed class InMemoryTreeQueries : ITreeQueries
        {
            public List<Database.Objects.Journal> Journals { get; } = new()
            {
                new Database.Objects.Journal { JournalId = 1, ParentId = 1, Name = "Root", Deleted = false },
                new Database.Objects.Journal { JournalId = 2, ParentId = 1, Name = "Praca", InboxName = "Quick Inbox", Deleted = false },
                new Database.Objects.Journal { JournalId = 3, ParentId = 2, Name = "Projekty", Deleted = false }
            };

            public Database.Objects.Journal GetRoot() => Journals.First(j => j.JournalId == 1);
            public List<Database.Objects.Journal> GetTree(string email, int parentId, bool includeArchived = false)
                => Journals.Where(j => j.ParentId == parentId && j.JournalId != j.ParentId && !j.Deleted).ToList();
            public List<Database.Objects.Journal> GetUserJournals(string email, bool includeArchived = false)
                => Journals.Where(j => j.JournalId != 1 && !j.Deleted && (includeArchived || !j.Archived)).ToList();
            public List<Database.Objects.Journal> GetJournalAncestors(int journalId) => new();
            public List<Database.Objects.Journal> GetChildJournals(int parentId, bool includeArchived = false)
                => Journals.Where(j => j.ParentId == parentId && j.JournalId != j.ParentId && !j.Deleted && (includeArchived || !j.Archived)).ToList();
            public List<int> GetFlatChildsIdPublic(int parentId, bool includeArchived = false)
                => Journals.Where(j => j.ParentId == parentId && j.JournalId != parentId).Select(j => j.JournalId).ToList();
            public Database.Objects.Journal GetTreeNode(int id) => Journals.FirstOrDefault(j => j.JournalId == id)!;
            public bool ValidateOnershipCall(string email, int[] treeIds) => treeIds.All(id => Journals.Any(j => j.JournalId == id));
            public Database.Objects.Journal GetJournalByPublicHash(string publicHash) => null!;
            public string GetJournalPath(int journalId) => Journals.FirstOrDefault(j => j.JournalId == journalId)?.Name ?? string.Empty;
            public Dictionary<int, string> GetJournalPaths(IEnumerable<int> journalIds)
                => journalIds.Distinct().ToDictionary(id => id, GetJournalPath);
        }

        private sealed class InMemoryTreeCommands : ITreeCommands
        {
            private readonly List<Database.Objects.Journal> _journals;
            private int _nextId = 50;

            public InMemoryTreeCommands(List<Database.Objects.Journal> journals) => _journals = journals;

            public Database.Objects.Journal AddTreeNode(int parentId, string name)
            {
                var node = new Database.Objects.Journal { JournalId = _nextId++, ParentId = parentId, Name = name, Deleted = false };
                _journals.Add(node);
                return node;
            }

            public int Delete(IEnumerable<int> treeIds) => 0;
            public void Move(int sourceId, int targetId) { }
            public Database.Objects.Journal RenameJournal(int journalId, string newName) => null!;
            public int? CheckIfTreeNodeExists(int parentId, string name) => null;
            public string GetPublicHash(int journalId) => "folder-hash";
            public Database.Objects.Journal SetInboxName(int journalId, string inboxName) => null!;
            public Database.Objects.Journal RemoveInboxName(int journalId) => null!;
            public Database.Objects.Journal SetGetTaskInbox(int journalId, int getTaskInboxElementId, string getTaskInboxName) => null!;
            public Database.Objects.Journal RemoveGetTaskInbox(int journalId) => null!;
            public Database.Objects.Journal UpdateGetTaskInboxName(int journalId, string getTaskInboxName) => null!;
            public Database.Objects.Journal ArchiveJournal(int journalId, bool archived = true) => null!;
        }

        private sealed class InMemoryPermissionCommands : IPermissionCommands
        {
            public void AddOwner(int userId, int treeId) { }
        }
    }
}
