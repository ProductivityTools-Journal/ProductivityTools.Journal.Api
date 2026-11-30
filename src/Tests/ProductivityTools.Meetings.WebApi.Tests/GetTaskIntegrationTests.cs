using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProductivityTools.Journal.WebApi;
using ProductivityTools.Journal.WebApi.Controllers;
using ProductivityTools.Journal.WebApi.Services;
using ProductivityTools.Meetings.CoreObjects;
using ProductivityTools.Meetings.Services;
using ProductivityTools.Meetings.WebApi.Controllers;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.Meetings.WebApi.Tests
{
    [TestClass]
    public class GetTaskIntegrationTests
    {
        private static IMapper CreateMapper()
        {
            var services = new ServiceCollection();
            services.AddAutoMapper(
                typeof(ProductivityTools.Meetings.WebApi.AutoMapper.PageProfile).Assembly,
                typeof(ProductivityTools.Meetings.Services.AutoMapper.TreeProfile).Assembly);
            return services.BuildServiceProvider().GetRequiredService<IMapper>();
        }

        private static IConfiguration CreateConfiguration()
        {
            return new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["GetTask3:BaseUrl"] = "http://localhost:8009/api/",
                    ["GetTask3:WebBaseUrl"] = "https://pt-tasks.web.app",
                    ["Journal:PublicBaseUrl"] = "https://journal.productivitytools.top"
                })
                .Build();
        }

        private static ControllerContext CreateAuthenticatedContext(string email = "owner@example.com", string authHeader = "Bearer test-jwt-token")
        {
            var httpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", email)
                }, "TestAuth"))
            };
            if (!string.IsNullOrEmpty(authHeader))
            {
                httpContext.Request.Headers["Authorization"] = authHeader;
            }
            return new ControllerContext { HttpContext = httpContext };
        }

        [TestMethod]
        public void SetGetTaskInbox_And_RemoveGetTaskInbox_UpdateColumnsWithoutTouchingJournalInboxName()
        {
            var mapper = CreateMapper();
            var treeQueries = new InMemoryTreeQueries(ownedJournalIds: new[] { 15 });
            var treeCommands = new InMemoryTreeCommands(treeQueries.Journals);
            var treeService = new TreeService(treeQueries, treeCommands, null!, null!, null!, mapper);
            var controller = new TreeController(treeService, null!, mapper)
            {
                ControllerContext = CreateAuthenticatedContext()
            };

            var setMethod = typeof(TreeController).GetMethod(nameof(TreeController.SetGetTaskInbox))!;
            var removeMethod = typeof(TreeController).GetMethod(nameof(TreeController.RemoveGetTaskInbox))!;
            Assert.IsTrue(setMethod.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(setMethod.GetCustomAttributes(typeof(AuthenticatedUsersAttribute), true).Any());
            Assert.IsTrue(removeMethod.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(removeMethod.GetCustomAttributes(typeof(AuthenticatedUsersAttribute), true).Any());

            var setResult = controller.SetGetTaskInbox(new SetGetTaskInboxRequest
            {
                JournalId = 15,
                GetTaskInboxElementId = 42,
                GetTaskInboxName = "iPawelPC"
            });

            var okSet = setResult.Result as OkObjectResult;
            Assert.IsNotNull(okSet);
            var updated = okSet!.Value as CoreObjects.Journal;
            Assert.IsNotNull(updated);
            Assert.AreEqual(42, updated!.GetTaskInboxElementId);
            Assert.AreEqual("iPawelPC", updated.GetTaskInboxName);
            Assert.AreEqual("QuickNoteShortcut", updated.InboxName);

            // Verify GetTree exposes the new fields too
            var tree = treeService.GetTree("owner@example.com");
            var rootNode = tree.Nodes.Single(x => x.Id == 15);
            Assert.AreEqual(42, rootNode.GetTaskInboxElementId);
            Assert.AreEqual("iPawelPC", rootNode.GetTaskInboxName);
            Assert.AreEqual("QuickNoteShortcut", rootNode.InboxName);

            var removeResult = controller.RemoveGetTaskInbox(new RemoveGetTaskInboxRequest { JournalId = 15 });
            var okRemove = removeResult.Result as OkObjectResult;
            Assert.IsNotNull(okRemove);
            var cleared = okRemove!.Value as CoreObjects.Journal;
            Assert.IsNotNull(cleared);
            Assert.IsNull(cleared!.GetTaskInboxElementId);
            Assert.IsNull(cleared.GetTaskInboxName);
            Assert.AreEqual("QuickNoteShortcut", cleared.InboxName);
        }

        [TestMethod]
        public void SetGetTaskInbox_ReturnsForbidden_WhenJournalNotOwned()
        {
            var mapper = CreateMapper();
            var treeQueries = new InMemoryTreeQueries(ownedJournalIds: new[] { 15 });
            var treeCommands = new InMemoryTreeCommands(treeQueries.Journals);
            var treeService = new TreeService(treeQueries, treeCommands, null!, null!, null!, mapper);
            var controller = new TreeController(treeService, null!, mapper)
            {
                ControllerContext = CreateAuthenticatedContext()
            };

            var res = controller.SetGetTaskInbox(new SetGetTaskInboxRequest
            {
                JournalId = 99,
                GetTaskInboxElementId = 42,
                GetTaskInboxName = "iPawelPC"
            });

            Assert.IsInstanceOfType(res.Result, typeof(StatusCodeResult));
            Assert.AreEqual(StatusCodes.Status403Forbidden, ((StatusCodeResult)res.Result!).StatusCode);
        }

        [TestMethod]
        public void ResolveDefaultGetTaskInbox_WalksNearestAncestorUpToKorzen_AndStopsBeforeSentinelRoot()
        {
            var mapper = CreateMapper();
            var treeQueries = new InMemoryTreeQueries(ownedJournalIds: new[] { 15, 16, 17, 20 });
            // Sentinel root (id=1) has inbox set only to prove it is ignored
            treeQueries.Journals.Single(x => x.JournalId == 1).GetTaskInboxElementId = 999;
            treeQueries.Journals.Single(x => x.JournalId == 1).GetTaskInboxName = "SentinelIgnored";
            // Korzeń 15 has default inbox 42
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxElementId = 42;
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName = "WorkInbox";

            var treeService = new TreeService(treeQueries, new InMemoryTreeCommands(treeQueries.Journals), null!, null!, null!, mapper);

            // Leaf folder 17 -> parent 16 -> Korzeń 15
            var fromLeaf = treeService.ResolveDefaultGetTaskInbox(17);
            Assert.IsNotNull(fromLeaf);
            Assert.AreEqual(15, fromLeaf!.Value.JournalId);
            Assert.AreEqual(42, fromLeaf.Value.InboxElementId);
            Assert.AreEqual("WorkInbox", fromLeaf.Value.InboxName);

            // Subfolder override on 16 takes precedence over Korzeń 15
            treeQueries.Journals.Single(x => x.JournalId == 16).GetTaskInboxElementId = 77;
            treeQueries.Journals.Single(x => x.JournalId == 16).GetTaskInboxName = "SubInbox";
            var fromOverriddenLeaf = treeService.ResolveDefaultGetTaskInbox(17);
            Assert.IsNotNull(fromOverriddenLeaf);
            Assert.AreEqual(16, fromOverriddenLeaf!.Value.JournalId);
            Assert.AreEqual(77, fromOverriddenLeaf.Value.InboxElementId);

            // Korzeń 20 without inbox does NOT inherit from sentinel Root (id=1)
            var unconfigured = treeService.ResolveDefaultGetTaskInbox(20);
            Assert.IsNull(unconfigured);
        }

        [TestMethod]
        public async Task GetTaskController_CreateTask_HappyPath_SendsExactPolishBackLinkAndPersistsLink()
        {
            var (controller, treeQueries, _, linkQueries, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17 });
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxElementId = 42;
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName = "iPawelPC";

            client.NextAddResponse = new GetTaskAddToInboxResponse
            {
                ElementId = 501,
                ParentId = 42,
                InboxName = "iPawelPC",
                Status = 10,
                AlreadyExisted = false
            };

            var clientTaskGuid = Guid.NewGuid();
            var actionResult = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = clientTaskGuid.ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Wyślij raport kwartalny",
                DetailsText = "Sprawdzić dane Q3\nDodać podsumowanie",
                PageTitle = "Spotkanie zarządu"
            });

            var ok = actionResult.Result as OkObjectResult;
            Assert.IsNotNull(ok);
            var body = ok!.Value as CreateGetTaskFromNoteResponse;
            Assert.IsNotNull(body);
            Assert.AreEqual(501, body!.GetTaskElementId);
            Assert.AreEqual("https://pt-tasks.web.app/?task=501", body.GetTaskUrl);
            Assert.AreEqual(42, body.InboxElementId);
            Assert.AreEqual("iPawelPC", body.InboxName);
            Assert.IsFalse(body.AlreadyExisted);

            // Verify downstream request payload & auth forwarding
            Assert.AreEqual("Bearer test-jwt-token", client.LastAuthorizationHeader);
            Assert.IsNotNull(client.LastAddRequest);
            Assert.AreEqual(42, client.LastAddRequest!.InboxElementId);
            Assert.AreEqual("Wyślij raport kwartalny", client.LastAddRequest.Name);
            Assert.AreEqual("Slate", client.LastAddRequest.DetailsType);
            Assert.AreEqual($"journal:{clientTaskGuid:D}", client.LastAddRequest.ExternalId);
            Assert.AreEqual("https://journal.productivitytools.top/List?treeId=17&pageId=842", client.LastAddRequest.SourceUrl);

            // Verify exact Plate Details JSON structure with Polish back-link
            using var doc = JsonDocument.Parse(client.LastAddRequest.Details);
            var blocks = doc.RootElement.EnumerateArray().ToList();
            Assert.AreEqual(4, blocks.Count);

            Assert.AreEqual("title", blocks[0].GetProperty("type").GetString());
            Assert.AreEqual("Wyślij raport kwartalny", blocks[0].GetProperty("children")[0].GetProperty("text").GetString());

            Assert.AreEqual("p", blocks[1].GetProperty("type").GetString());
            var linkBlockChildren = blocks[1].GetProperty("children").EnumerateArray().ToList();
            Assert.AreEqual(3, linkBlockChildren.Count);
            Assert.AreEqual("Zadanie utworzone w ", linkBlockChildren[0].GetProperty("text").GetString());
            Assert.AreEqual("a", linkBlockChildren[1].GetProperty("type").GetString());
            Assert.AreEqual("https://journal.productivitytools.top/List?treeId=17&pageId=842", linkBlockChildren[1].GetProperty("url").GetString());
            Assert.AreEqual("notatce", linkBlockChildren[1].GetProperty("children")[0].GetProperty("text").GetString());
            Assert.AreEqual("", linkBlockChildren[2].GetProperty("text").GetString());

            Assert.AreEqual("p", blocks[2].GetProperty("type").GetString());
            Assert.AreEqual("Sprawdzić dane Q3", blocks[2].GetProperty("children")[0].GetProperty("text").GetString());
            Assert.AreEqual("p", blocks[3].GetProperty("type").GetString());
            Assert.AreEqual("Dodać podsumowanie", blocks[3].GetProperty("children")[0].GetProperty("text").GetString());

            // Verify PageTaskLink persisted
            var savedLink = linkQueries.GetByClientTaskId(clientTaskGuid);
            Assert.IsNotNull(savedLink);
            Assert.AreEqual(501, savedLink!.GetTaskElementId);
            Assert.AreEqual(842, savedLink.PageId);
            Assert.AreEqual(17, savedLink.JournalId);
            Assert.AreEqual(42, savedLink.GetTaskInboxElementId);
        }

        [TestMethod]
        public async Task GetTaskController_CreateTask_IdempotentRetry_ReturnsExistingLinkWithoutCallingGetTask()
        {
            var (controller, treeQueries, _, linkQueries, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17 });
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxElementId = 42;
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName = "iPawelPC";

            var clientTaskGuid = Guid.NewGuid();
            linkQueries.Links.Add(new Database.Objects.PageTaskLink
            {
                PageTaskLinkId = 1,
                ClientTaskId = clientTaskGuid,
                PageId = 842,
                JournalId = 17,
                GetTaskElementId = 777,
                GetTaskInboxElementId = 42,
                GetTaskInboxName = "iPawelPC",
                CreatedAt = DateTime.UtcNow
            });

            var result = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = clientTaskGuid.ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Retry task"
            });

            var ok = result.Result as OkObjectResult;
            Assert.IsNotNull(ok);
            var body = ok!.Value as CreateGetTaskFromNoteResponse;
            Assert.IsNotNull(body);
            Assert.AreEqual(777, body!.GetTaskElementId);
            Assert.AreEqual("https://pt-tasks.web.app/?task=777", body.GetTaskUrl);
            Assert.IsTrue(body.AlreadyExisted);
            Assert.AreEqual(0, client.AddCallCount);
        }

        [TestMethod]
        public async Task GetTaskController_CreateTask_Returns400NoDefaultInbox_WhenUnconfigured()
        {
            var (controller, _, _, _, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17, 20 });

            var result = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 843,
                JournalId = 20,
                Title = "Task without inbox"
            });

            var badReq = result.Result as BadRequestObjectResult;
            Assert.IsNotNull(badReq);
            var json = JsonSerializer.Serialize(badReq!.Value);
            using var doc = JsonDocument.Parse(json);
            Assert.AreEqual("NO_DEFAULT_INBOX", doc.RootElement.GetProperty("code").GetString());
            Assert.AreEqual(0, client.AddCallCount);
        }

        [TestMethod]
        public async Task GetTaskController_CreateTask_LazilyRefreshesRenamedInboxNameCache()
        {
            var (controller, treeQueries, _, _, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17 });
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxElementId = 42;
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName = "OldInboxName";

            client.NextAddResponse = new GetTaskAddToInboxResponse
            {
                ElementId = 502,
                ParentId = 42,
                InboxName = "RenamedInbox",
                Status = 10,
                AlreadyExisted = false
            };

            var result = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Cache refresh test"
            });

            var ok = result.Result as OkObjectResult;
            Assert.IsNotNull(ok);
            var body = ok!.Value as CreateGetTaskFromNoteResponse;
            Assert.AreEqual("RenamedInbox", body!.InboxName);
            // Verified cached name updated on the Korzeń node (15)
            Assert.AreEqual("RenamedInbox", treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName);
        }

        [TestMethod]
        public async Task GetTaskController_Propagates401_404_409_And_503_FromGetTaskClient()
        {
            var (controller, treeQueries, _, _, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17 });
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxElementId = 42;
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName = "iPawelPC";

            // 401 on GetInboxes
            client.ExceptionToThrow = new GetTaskClientException(401, "UNAUTHORIZED", "Token expired");
            var unauthInboxes = await controller.GetInboxes();
            Assert.IsInstanceOfType(unauthInboxes.Result, typeof(UnauthorizedResult));

            // 401 on CreateTask
            var unauthTask = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Test"
            });
            Assert.IsInstanceOfType(unauthTask.Result, typeof(UnauthorizedResult));

            // 404 INBOX_DELETED
            client.ExceptionToThrow = new GetTaskClientException(404, "INBOX_DELETED", "Inbox deleted");
            var deletedRes = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Test"
            });
            var deletedObj = deletedRes.Result as ObjectResult;
            Assert.IsNotNull(deletedObj);
            Assert.AreEqual(404, deletedObj!.StatusCode);
            Assert.AreEqual("INBOX_DELETED", JsonDocument.Parse(JsonSerializer.Serialize(deletedObj.Value)).RootElement.GetProperty("code").GetString());

            // 409 INBOX_CLEARED
            client.ExceptionToThrow = new GetTaskClientException(409, "INBOX_CLEARED", "Inbox cleared");
            var clearedRes = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Test"
            });
            var clearedObj = clearedRes.Result as ObjectResult;
            Assert.IsNotNull(clearedObj);
            Assert.AreEqual(409, clearedObj!.StatusCode);
            Assert.AreEqual("INBOX_CLEARED", JsonDocument.Parse(JsonSerializer.Serialize(clearedObj.Value)).RootElement.GetProperty("code").GetString());

            // 503 Unavailable/Timeout
            client.ExceptionToThrow = new GetTaskClientException(503, "GETTASK_UNAVAILABLE", "Service down");
            var unavailRes = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Test"
            });
            var unavailObj = unavailRes.Result as ObjectResult;
            Assert.IsNotNull(unavailObj);
            Assert.AreEqual(503, unavailObj!.StatusCode);
            Assert.AreEqual("GETTASK_UNAVAILABLE", JsonDocument.Parse(JsonSerializer.Serialize(unavailObj.Value)).RootElement.GetProperty("code").GetString());
        }

        [TestMethod]
        public async Task GetTaskClient_ForwardsBearerHeader_AndMapsUpstreamHttpErrors()
        {
            HttpRequestMessage? captured = null;
            var handler = new StubHttpMessageHandler((req, ct) =>
            {
                captured = req;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "[{\"elementId\":42,\"inboxName\":\"iPawelPC\",\"name\":\"iPawelPC\",\"type\":2,\"path\":\"Main / iPawelPC\"}]",
                        Encoding.UTF8,
                        "application/json")
                });
            });
            var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8009/api/") };
            var client = new GetTaskClient(httpClient);

            var inboxes = await client.GetInboxesAsync("Bearer my-firebase-jwt");
            Assert.AreEqual(1, inboxes.Count);
            Assert.AreEqual(42, inboxes[0].ElementId);
            Assert.AreEqual("iPawelPC", inboxes[0].InboxName);
            Assert.AreEqual("http://localhost:8009/api/Task/Inboxes", captured!.RequestUri!.ToString());
            Assert.AreEqual("Bearer my-firebase-jwt", captured.Headers.Authorization!.ToString());

            // 404 INBOX_DELETED
            var deletedClient = new GetTaskClient(new HttpClient(new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("{\"code\":\"INBOX_DELETED\",\"message\":\"Missing inbox\"}", Encoding.UTF8, "application/json")
                }))) { BaseAddress = new Uri("http://localhost:8009/api/") });
            var ex404 = await Assert.ThrowsExceptionAsync<GetTaskClientException>(() =>
                deletedClient.AddToInboxAsync(new GetTaskAddToInboxRequest { InboxElementId = 42, Name = "x" }, "Bearer jwt"));
            Assert.AreEqual(404, ex404.StatusCode);
            Assert.AreEqual("INBOX_DELETED", ex404.ErrorCode);

            // 409 INBOX_CLEARED
            var clearedClient = new GetTaskClient(new HttpClient(new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = new StringContent("{\"code\":\"INBOX_CLEARED\",\"message\":\"Cleared\"}", Encoding.UTF8, "application/json")
                }))) { BaseAddress = new Uri("http://localhost:8009/api/") });
            var ex409 = await Assert.ThrowsExceptionAsync<GetTaskClientException>(() =>
                clearedClient.AddToInboxAsync(new GetTaskAddToInboxRequest { InboxElementId = 42, Name = "x" }, "Bearer jwt"));
            Assert.AreEqual(409, ex409.StatusCode);
            Assert.AreEqual("INBOX_CLEARED", ex409.ErrorCode);

            // Network error -> 503
            var downClient = new GetTaskClient(new HttpClient(new StubHttpMessageHandler((_, _) =>
                throw new HttpRequestException("Connection refused"))) { BaseAddress = new Uri("http://localhost:8009/api/") });
            var ex503 = await Assert.ThrowsExceptionAsync<GetTaskClientException>(() =>
                downClient.GetInboxesAsync("Bearer jwt"));
            Assert.AreEqual(503, ex503.StatusCode);
        }

        [TestMethod]
        public void GetTaskController_HasAuthorizeAndAuthenticatedUsersAttributes()
        {
            var ctrlType = typeof(GetTaskController);
            Assert.IsTrue(ctrlType.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(ctrlType.GetCustomAttributes(typeof(AuthenticatedUsersAttribute), true).Any());
        }

        [TestMethod]
        public async Task GetTaskController_CreateTask_UsesOverrideInbox_AndDoesNotModifyKorzenCache()
        {
            var (controller, treeQueries, _, _, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17, 20 });
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxElementId = 42;
            treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName = "OriginalInbox";

            client.NextAddResponse = new GetTaskAddToInboxResponse
            {
                ElementId = 601,
                ParentId = 88,
                InboxName = "OverrideInbox",
                Status = 10,
                AlreadyExisted = false
            };

            var result = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Override task",
                OverrideInboxElementId = 88
            });

            var ok = result.Result as OkObjectResult;
            Assert.IsNotNull(ok);
            var body = ok!.Value as CreateGetTaskFromNoteResponse;
            Assert.AreEqual(601, body!.GetTaskElementId);
            Assert.AreEqual(88, body.InboxElementId);
            Assert.AreEqual("OverrideInbox", body.InboxName);
            Assert.AreEqual(88, client.LastAddRequest!.InboxElementId);
            Assert.AreEqual("OriginalInbox", treeQueries.Journals.Single(x => x.JournalId == 15).GetTaskInboxName);
        }

        [TestMethod]
        public async Task GetTaskController_CreateTask_Returns403_WhenPageOrJournalOrExistingLinkNotOwned()
        {
            var (controller, _, _, linkQueries, _, client) = CreateGetTaskHarness(ownedJournalIds: new[] { 15, 16, 17 });

            // Unowned journalId
            var unownedJournal = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = Guid.NewGuid().ToString(),
                PageId = 842,
                JournalId = 99,
                Title = "Denied"
            });
            Assert.IsInstanceOfType(unownedJournal.Result, typeof(StatusCodeResult));
            Assert.AreEqual(StatusCodes.Status403Forbidden, ((StatusCodeResult)unownedJournal.Result!).StatusCode);

            // Existing PageTaskLink owned by another user's journal (99)
            var stolenGuid = Guid.NewGuid();
            linkQueries.Links.Add(new Database.Objects.PageTaskLink
            {
                PageTaskLinkId = 5,
                ClientTaskId = stolenGuid,
                PageId = 999,
                JournalId = 99,
                GetTaskElementId = 1234,
                GetTaskInboxElementId = 55,
                GetTaskInboxName = "Secret"
            });

            var stolenLinkRes = await controller.CreateTask(new CreateGetTaskFromNoteRequest
            {
                ClientTaskId = stolenGuid.ToString(),
                PageId = 842,
                JournalId = 17,
                Title = "Probe"
            });
            Assert.IsInstanceOfType(stolenLinkRes.Result, typeof(StatusCodeResult));
            Assert.AreEqual(StatusCodes.Status403Forbidden, ((StatusCodeResult)stolenLinkRes.Result!).StatusCode);
            Assert.AreEqual(0, client.AddCallCount);
        }

        private static (
            GetTaskController Controller,
            InMemoryTreeQueries TreeQueries,
            InMemoryTreeCommands TreeCommands,
            InMemoryPageTaskLinkQueries LinkQueries,
            InMemoryPageTaskLinkCommands LinkCommands,
            FakeGetTaskClient Client)
            CreateGetTaskHarness(IEnumerable<int> ownedJournalIds)
        {
            var mapper = CreateMapper();
            var treeQueries = new InMemoryTreeQueries(ownedJournalIds);
            var treeCommands = new InMemoryTreeCommands(treeQueries.Journals);
            var treeService = new TreeService(treeQueries, treeCommands, null!, null!, null!, mapper);
            var meetingQueries = new InMemoryMeetingQueries();
            var linkQueries = new InMemoryPageTaskLinkQueries();
            var linkCommands = new InMemoryPageTaskLinkCommands(linkQueries.Links);
            var client = new FakeGetTaskClient();

            var controller = new GetTaskController(
                client,
                treeService,
                treeQueries,
                meetingQueries,
                linkQueries,
                linkCommands,
                CreateConfiguration())
            {
                ControllerContext = CreateAuthenticatedContext()
            };

            return (controller, treeQueries, treeCommands, linkQueries, linkCommands, client);
        }

        private class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
            public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) => _handler = handler;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => _handler(request, cancellationToken);
        }

        private class FakeGetTaskClient : IGetTaskClient
        {
            public List<GetTaskInboxDto> Inboxes { get; set; } = new();
            public GetTaskAddToInboxResponse NextAddResponse { get; set; } = new()
            {
                ElementId = 500,
                ParentId = 42,
                InboxName = "iPawelPC",
                Status = 10,
                AlreadyExisted = false
            };
            public GetTaskClientException? ExceptionToThrow { get; set; }
            public GetTaskAddToInboxRequest? LastAddRequest { get; private set; }
            public string? LastAuthorizationHeader { get; private set; }
            public int AddCallCount { get; private set; }

            public Task<List<GetTaskInboxDto>> GetInboxesAsync(string authorizationHeader, CancellationToken cancellationToken = default)
            {
                LastAuthorizationHeader = authorizationHeader;
                if (ExceptionToThrow != null) throw ExceptionToThrow;
                return Task.FromResult(Inboxes);
            }

            public Task<GetTaskAddToInboxResponse> AddToInboxAsync(GetTaskAddToInboxRequest request, string authorizationHeader, CancellationToken cancellationToken = default)
            {
                AddCallCount++;
                LastAddRequest = request;
                LastAuthorizationHeader = authorizationHeader;
                if (ExceptionToThrow != null) throw ExceptionToThrow;
                return Task.FromResult(NextAddResponse);
            }
        }

        private class InMemoryMeetingQueries : IMeetingQueries
        {
            public List<Database.Objects.Page> Pages { get; } = new()
            {
                new Database.Objects.Page { PageId = 842, JournalId = 17, Subject = "Meeting Notes", Deleted = false },
                new Database.Objects.Page { PageId = 843, JournalId = 20, Subject = "Unconfigured Root Note", Deleted = false }
            };

            public List<Database.Objects.Page> GetPages() => Pages;
            public List<Database.Objects.Page> GetPages(string email, List<int> treeNodeIds) => Pages;
            public List<Database.Objects.Page> GetPagesForVerifiedJournals(List<int> treeNodeIds, bool fullSync = false) => Pages;
            public Database.Objects.Page GetPage(string email, int id) => Pages.SingleOrDefault(x => x.PageId == id)!;
            public Database.Objects.Page GetPageById(int id) => Pages.SingleOrDefault(x => x.PageId == id)!;
            public Database.Objects.Page GetPageByPublicHash(string publicHash) => null!;
            public List<Database.Objects.Page> GetPagesByJournalIds(List<int> journalIds) => new();
            public List<Database.Objects.Page> GetPagesWithoutPlainText(int count = 1000) => new();
            public (List<Database.Objects.Page> Items, int TotalCount) SearchPages(List<int> verifiedJournalIds, List<string> tokens, int skip, int take) => (new List<Database.Objects.Page>(), 0);
            public string GetServerName() => string.Empty;
        }

        private class InMemoryPageTaskLinkQueries : IPageTaskLinkQueries
        {
            public List<Database.Objects.PageTaskLink> Links { get; } = new();
            public Database.Objects.PageTaskLink GetByClientTaskId(Guid clientTaskId) => Links.SingleOrDefault(x => x.ClientTaskId == clientTaskId)!;
        }

        private class InMemoryPageTaskLinkCommands : IPageTaskLinkCommands
        {
            private readonly List<Database.Objects.PageTaskLink> _links;
            private int _nextId = 1;
            public InMemoryPageTaskLinkCommands(List<Database.Objects.PageTaskLink> links) => _links = links;
            public Database.Objects.PageTaskLink Add(Database.Objects.PageTaskLink link)
            {
                var existing = _links.SingleOrDefault(x => x.ClientTaskId == link.ClientTaskId);
                if (existing != null) return existing;
                link.PageTaskLinkId = _nextId++;
                _links.Add(link);
                return link;
            }
        }

        private class InMemoryTreeQueries : ITreeQueries
        {
            private readonly HashSet<int> _ownedJournalIds;

            public InMemoryTreeQueries(IEnumerable<int> ownedJournalIds)
            {
                _ownedJournalIds = new HashSet<int>(ownedJournalIds);
            }

            public List<Database.Objects.Journal> Journals { get; } = new()
            {
                new Database.Objects.Journal { JournalId = 1, ParentId = null, Name = "Root", Deleted = false },
                new Database.Objects.Journal { JournalId = 15, ParentId = 1, Name = "Work Root", InboxName = "QuickNoteShortcut", Deleted = false },
                new Database.Objects.Journal { JournalId = 16, ParentId = 15, Name = "Projects", Deleted = false },
                new Database.Objects.Journal { JournalId = 17, ParentId = 16, Name = "Q3 Notes", Deleted = false },
                new Database.Objects.Journal { JournalId = 20, ParentId = 1, Name = "Personal Root", Deleted = false },
                new Database.Objects.Journal { JournalId = 99, ParentId = 1, Name = "Other User Root", Deleted = false }
            };

            public Database.Objects.Journal GetRoot() => Journals.First(x => x.JournalId == 1);
            public List<Database.Objects.Journal> GetTree(string email, int parentId, bool includeArchived = false)
                => Journals.Where(x => x.ParentId == parentId && !x.Deleted && (includeArchived || !x.Archived)).ToList();
            public List<Database.Objects.Journal> GetUserJournals(string email, bool includeArchived = false)
                => Journals.Where(x => x.JournalId != 1 && _ownedJournalIds.Contains(x.JournalId) && !x.Deleted && (includeArchived || !x.Archived)).ToList();
            public List<Database.Objects.Journal> GetJournalAncestors(int journalId)
            {
                var result = new List<Database.Objects.Journal>();
                int? currentId = journalId;
                while (currentId.HasValue)
                {
                    var node = Journals.SingleOrDefault(x => x.JournalId == currentId.Value && !x.Deleted);
                    if (node == null || node.JournalId == 1 || node.ParentId == null || node.Name == "Root")
                    {
                        break;
                    }
                    result.Add(node);
                    if (node.ParentId == node.JournalId)
                    {
                        break;
                    }
                    currentId = node.ParentId;
                }
                return result;
            }
            public Database.Objects.Journal GetTreeNode(int id) => Journals.SingleOrDefault(x => x.JournalId == id)!;
            public bool ValidateOnershipCall(string email, int[] treeIds) => treeIds.All(id => _ownedJournalIds.Contains(id));
            public Database.Objects.Journal GetJournalByPublicHash(string publicHash) => null!;
            public List<Database.Objects.Journal> GetChildJournals(int parentId, bool includeArchived = false) => new();
            public string GetJournalPath(int journalId) => string.Empty;
            public Dictionary<int, string> GetJournalPaths(IEnumerable<int> journalIds) => new();
            public List<int> GetFlatChildsIdPublic(int parentId, bool includeArchived = false) => new();
        }

        private class InMemoryTreeCommands : ITreeCommands
        {
            private readonly List<Database.Objects.Journal> _journals;
            public InMemoryTreeCommands(List<Database.Objects.Journal> journals) => _journals = journals;
            public Database.Objects.Journal AddTreeNode(int parentId, string name) => throw new NotImplementedException();
            public int Delete(IEnumerable<int> treeIds) => throw new NotImplementedException();
            public void Move(int sourceId, int targetId) => throw new NotImplementedException();
            public Database.Objects.Journal RenameJournal(int journalId, string newName) => throw new NotImplementedException();
            public int? CheckIfTreeNodeExists(int parentId, string name) => throw new NotImplementedException();
            public string GetPublicHash(int journalId) => throw new NotImplementedException();
            public Database.Objects.Journal SetInboxName(int journalId, string inboxName) => throw new NotImplementedException();
            public Database.Objects.Journal RemoveInboxName(int journalId) => throw new NotImplementedException();
            public Database.Objects.Journal SetGetTaskInbox(int journalId, int getTaskInboxElementId, string getTaskInboxName)
            {
                var j = _journals.SingleOrDefault(x => x.JournalId == journalId);
                if (j == null) return null!;
                j.GetTaskInboxElementId = getTaskInboxElementId;
                j.GetTaskInboxName = getTaskInboxName;
                return j;
            }
            public Database.Objects.Journal RemoveGetTaskInbox(int journalId)
            {
                var j = _journals.SingleOrDefault(x => x.JournalId == journalId);
                if (j == null) return null!;
                j.GetTaskInboxElementId = null;
                j.GetTaskInboxName = null;
                return j;
            }
            public Database.Objects.Journal UpdateGetTaskInboxName(int journalId, string getTaskInboxName)
            {
                var j = _journals.SingleOrDefault(x => x.JournalId == journalId);
                if (j == null) return null!;
                j.GetTaskInboxName = getTaskInboxName;
                return j;
            }
            public Database.Objects.Journal ArchiveJournal(int journalId, bool archived = true) => throw new NotImplementedException();
        }
    }
}
