using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProductivityTools.Journal.WebApi;
using ProductivityTools.Meetings.CoreObjects;
using ProductivityTools.Meetings.Services;
using ProductivityTools.Meetings.WebApi.Controllers;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;

namespace ProductivityTools.Meetings.WebApi.Tests
{
    [TestClass]
    public class UnitTest1
    {
        private IConfiguration _config;
        public IConfiguration Configuration
        {
            get
            {
                if (_config == null)
                {
                    var builder = new ConfigurationBuilder().AddJsonFile($"testsettings.json", optional: false);
                    _config = builder.Build();
                }

                return _config;
            }
        }

        public ServiceProvider ServiceProvider
        {
            get
            {
                var services = new ServiceCollection();

                services.AddSingleton<IConfiguration>(Configuration);


                //services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

                services.AddControllers();
                services.ConfigureServicesTreeService();
                services.ConfigureServicesQueries();
                services.ConfigureServicesCommands();
                services.AddAutoMapper(
                    typeof(ProductivityTools.Meetings.WebApi.AutoMapper.PageProfile).Assembly,
                    typeof(ProductivityTools.Meetings.Services.AutoMapper.TreeProfile).Assembly);
                return services.BuildServiceProvider();
            }
        }

        IPageService MeetingService => ServiceProvider.GetService<IPageService>();
        IMeetingQueries MeetingQueries => ServiceProvider.GetService<IMeetingQueries>();
        IJournalCommands MeetingCommands => ServiceProvider.GetService<IJournalCommands>();
        ITreeService TreeService => ServiceProvider.GetService<ITreeService>();
        IMapper Mapper => ServiceProvider.GetService<IMapper>();



        //[TestMethod]
        //public void GetDateTest()
        //{
        //    var controler = new PageController(MeetingQueries, null, null,null, null, null, null);
        //    var result = controler?.GetDate();
        //    Assert.IsNotNull(result);
        //}


        //[TestMethod]
        //public void GetMeetingsTest()
        //{

        //    var controler = new PageController(null, null, MeetingService, null,null, null, null);
        //    var result = controler.GetList(new CoreObjects.MeetingListRequest { DrillDown = true, Id = null });
        //    Assert.IsNotNull(result);
        //}

        //[TestMethod]
        //public void GetMeetingTest()
        //{
        //    var controler = new MeetingsController(MeetingQueries, null, null, Mapper, null, null);
        //    var result = controler.Get(new CoreObjects.JournalId { Id = 1 });
        //    Assert.IsNotNull(result);
        //}

        //[TestMethod]
        //public void AddMeetingTest()
        //{
        //    var controler = new MeetingsController(null, MeetingCommands, null, Mapper, null, null);
        //    var result = controler.Save(new CoreObjects.Page
        //    {
        //        Date = DateTime.Now,
        //        Subject = "Test Journal",
        //        JournalId = 1,
        //        NotesList = new System.Collections.Generic.List<CoreObjects.JournalItemNotes>() {
        //            new CoreObjects.JournalItemNotes {
        //                Type = "xxx",
        //                Notes = "Notes" } }
        //    });
        //    Assert.IsNotNull(result);
        //}

        //[TestMethod]
        //public void DeleteJournalItemDetails()
        //{
        //    var controler = new MeetingsController(MeetingQueries, MeetingCommands,MeetingService, Mapper, null, null);
        //    var journalList = controler.GetList(new CoreObjects.MeetingListRequest { DrillDown = true, Id = null });
        //    var journalElement = journalList[0];
        //    var lastElement = journalElement.NotesList.Last();
        //    lastElement.Status = "Deleted";

        //    controler.Update(journalElement);
            
        //}

        //[TestMethod]
        //public void MoveTreeItem()
        //{
        //    var treeController = new TreeController(TreeService,Mapper);


        //    var tree=treeController.GetTree();
        //    var parent = tree.First().Nodes.Last();

        //    var treeId=treeController.AddTreeNode(new NewTreeNodeRequest() {  Name = "Test", ParentId = parent.Id });

        //    MoveTreeRequest request = new MoveTreeRequest();
        //    request.SourceId = treeId;
        //    request.ParentTargetId = tree.First().Id;

        //    var r= treeController.MoveTree(request);
        //    Assert.IsInstanceOfType(r, typeof(OkResult));

        //}

        [TestMethod]
        public void GetTree_FiltersArchivedByDefault_AndIncludesWhenRequested()
        {
            var fakeQueries = new FakeTreeQueries();
            var fakeCommands = new FakeTreeCommands(fakeQueries.Journals);
            var treeService = new TreeService(fakeQueries, fakeCommands, null!, null!, null!, Mapper);

            var defaultTree = treeService.GetTree("test@example.com");
            Assert.IsNotNull(defaultTree);
            Assert.AreEqual(1, defaultTree.Nodes.Count);
            Assert.AreEqual("Active Node", defaultTree.Nodes[0].Name);
            Assert.IsFalse(defaultTree.Nodes[0].Archived);

            var allTree = treeService.GetTree("test@example.com", includeArchived: true);
            Assert.IsNotNull(allTree);
            Assert.AreEqual(2, allTree.Nodes.Count);
            var archivedNode = allTree.Nodes.Single(x => x.Name == "Archived Node");
            Assert.IsTrue(archivedNode.Archived);
            Assert.AreEqual(1, archivedNode.Nodes.Count);
            Assert.AreEqual("Child Of Archived", archivedNode.Nodes[0].Name);
        }

        [TestMethod]
        public void ArchiveJournal_TogglesArchivedFlag()
        {
            var fakeQueries = new FakeTreeQueries();
            var fakeCommands = new FakeTreeCommands(fakeQueries.Journals);
            var treeService = new TreeService(fakeQueries, fakeCommands, null!, null!, null!, Mapper);

            var archived = treeService.ArchiveJournal("test@example.com", 2, true);
            Assert.IsTrue(archived.Archived);
            Assert.AreEqual(0, treeService.GetTree("test@example.com", includeArchived: false).Nodes.Count);
            Assert.AreEqual(2, treeService.GetTree("test@example.com", includeArchived: true).Nodes.Count);

            var unarchived = treeService.ArchiveJournal("test@example.com", 2, false);
            Assert.IsFalse(unarchived.Archived);
            Assert.AreEqual(1, treeService.GetTree("test@example.com", includeArchived: false).Nodes.Count);
        }

        [TestMethod]
        public void DeletePage_IsIdempotent_WhenPageDoesNotExist()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var pageService = new PageService(fakeQueries, fakeCommands, null!, null!, Mapper);

            pageService.DeletePage("test@example.com", 10);
            Assert.AreEqual(1, fakeCommands.DeleteCalls);
            Assert.AreEqual(0, fakeQueries.Pages.Count);

            // Second delete for the already-deleted page should succeed idempotently without calling Delete(null)
            pageService.DeletePage("test@example.com", 10);
            Assert.AreEqual(1, fakeCommands.DeleteCalls);
        }

        [TestMethod]
        public void SavePage_Succeeds_WhenUserOwnsJournal()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            var saved = pageService.SavePage("owner@example.com", new CoreObjects.Page
            {
                JournalId = 2,
                Subject = "New Note",
                Content = "[]"
            });

            Assert.IsNotNull(saved.PageId);
            Assert.AreEqual(1, fakeCommands.SaveCalls);
            CollectionAssert.AreEquivalent(new[] { 2 }, fakeTreeQueries.LastVerifiedTreeIds);
        }

        [TestMethod]
        public void SavePage_ThrowsUnauthorized_WhenUserDoesNotOwnJournal()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<UnauthorizedAccessException>(() =>
                pageService.SavePage("owner@example.com", new CoreObjects.Page
                {
                    JournalId = 99,
                    Subject = "Unauthorized Note",
                    Content = "[]"
                }));
            Assert.AreEqual(0, fakeCommands.SaveCalls);
        }

        [TestMethod]
        public void SavePage_ThrowsArgumentException_WhenJournalIdMissingOrInvalid()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<ArgumentException>(() =>
                pageService.SavePage("owner@example.com", new CoreObjects.Page { JournalId = null, Subject = "No Journal" }));
            Assert.ThrowsException<ArgumentException>(() =>
                pageService.SavePage("owner@example.com", new CoreObjects.Page { JournalId = 0, Subject = "Zero Journal" }));
            Assert.AreEqual(0, fakeCommands.SaveCalls);
        }

        [TestMethod]
        public void SavePage_WithExistingPageId_ThrowsUnauthorized_WhenExistingPageJournalNotOwned()
        {
            var fakeQueries = new FakeMeetingQueries();
            fakeQueries.Pages.Add(new Database.Objects.Page { PageId = 20, JournalId = 99, Subject = "Victim Page", Deleted = false });
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<UnauthorizedAccessException>(() =>
                pageService.SavePage("attacker@example.com", new CoreObjects.Page
                {
                    PageId = 20,
                    JournalId = 2, // attacker owns 2, but existing page belongs to 99
                    Subject = "Hijacked"
                }));
            Assert.AreEqual(0, fakeCommands.SaveCalls);
            CollectionAssert.AreEquivalent(new[] { 99, 2 }, fakeTreeQueries.LastVerifiedTreeIds);
        }

        [TestMethod]
        public void UpdatePage_Succeeds_WhenUserOwnsExistingAndTargetJournal()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2, 3 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            // Same journal update
            pageService.UpdatePage("owner@example.com", new CoreObjects.Page
            {
                PageId = 10,
                JournalId = 2,
                Subject = "Updated Subject"
            });
            Assert.AreEqual(1, fakeCommands.UpdateCalls);
            CollectionAssert.AreEquivalent(new[] { 2 }, fakeTreeQueries.LastVerifiedTreeIds);

            // Cross-folder move between two owned journals
            pageService.UpdatePage("owner@example.com", new CoreObjects.Page
            {
                PageId = 10,
                JournalId = 3,
                Subject = "Moved Subject"
            });
            Assert.AreEqual(2, fakeCommands.UpdateCalls);
            CollectionAssert.AreEquivalent(new[] { 2, 3 }, fakeTreeQueries.LastVerifiedTreeIds);
        }

        [TestMethod]
        public void UpdatePage_And_SavePage_PreserveExistingPublicHash_WhenClientSendsNullOrDifferentHash()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            // Generate public hash once
            var generatedHash = pageService.GetPublicHash("owner@example.com", 10);
            Assert.IsFalse(string.IsNullOrEmpty(generatedHash));

            // Client updates page with PublicHash = null (e.g. autosave before refreshing page list)
            pageService.UpdatePage("owner@example.com", new CoreObjects.Page
            {
                PageId = 10,
                JournalId = 2,
                Subject = "Edited After Copy Link",
                PublicHash = null
            });

            Assert.AreEqual(generatedHash, fakeQueries.GetPageById(10).PublicHash);
            Assert.AreEqual(generatedHash, pageService.GetPublicHash("owner@example.com", 10));

            // Client updates via SavePage with a different/null PublicHash
            var saved = pageService.SavePage("owner@example.com", new CoreObjects.Page
            {
                PageId = 10,
                JournalId = 2,
                Subject = "Saved Existing Page",
                PublicHash = "client-spoofed-hash"
            });

            Assert.AreEqual(generatedHash, saved.PublicHash);
            Assert.AreEqual(generatedHash, fakeQueries.GetPageById(10).PublicHash);
        }

        [TestMethod]
        public void UpdatePage_ThrowsUnauthorized_WhenCallerSuppliesOwnedJournalIdForUnownedExistingPage()
        {
            var fakeQueries = new FakeMeetingQueries();
            fakeQueries.Pages.Add(new Database.Objects.Page { PageId = 20, JournalId = 99, Subject = "Victim Page", Deleted = false });
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<UnauthorizedAccessException>(() =>
                pageService.UpdatePage("attacker@example.com", new CoreObjects.Page
                {
                    PageId = 20,
                    JournalId = 2, // attacker owns 2, NOT existing page's journal 99
                    Subject = "Hijacked"
                }));
            Assert.AreEqual(0, fakeCommands.UpdateCalls);
            CollectionAssert.AreEquivalent(new[] { 99, 2 }, fakeTreeQueries.LastVerifiedTreeIds);
        }

        [TestMethod]
        public void UpdatePage_ThrowsUnauthorized_WhenMovingOwnedPageToUnownedJournal()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<UnauthorizedAccessException>(() =>
                pageService.UpdatePage("owner@example.com", new CoreObjects.Page
                {
                    PageId = 10,
                    JournalId = 99,
                    Subject = "Moved to unowned"
                }));
            Assert.AreEqual(0, fakeCommands.UpdateCalls);
            CollectionAssert.AreEquivalent(new[] { 2, 99 }, fakeTreeQueries.LastVerifiedTreeIds);
        }

        [TestMethod]
        public void UpdatePage_ThrowsKeyNotFound_WhenPageDoesNotExistOrIsDeleted()
        {
            var fakeQueries = new FakeMeetingQueries();
            fakeQueries.Pages.Add(new Database.Objects.Page { PageId = 30, JournalId = 2, Subject = "Deleted Page", Deleted = true });
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<KeyNotFoundException>(() =>
                pageService.UpdatePage("owner@example.com", new CoreObjects.Page { PageId = 999, JournalId = 2 }));
            Assert.ThrowsException<KeyNotFoundException>(() =>
                pageService.UpdatePage("owner@example.com", new CoreObjects.Page { PageId = 30, JournalId = 2 }));
            Assert.AreEqual(0, fakeCommands.UpdateCalls);
        }

        [TestMethod]
        public void UpdatePage_ThrowsArgumentException_WhenPageIdOrJournalIdInvalid()
        {
            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            Assert.ThrowsException<ArgumentException>(() =>
                pageService.UpdatePage("owner@example.com", new CoreObjects.Page { PageId = null, JournalId = 2 }));
            Assert.ThrowsException<ArgumentException>(() =>
                pageService.UpdatePage("owner@example.com", new CoreObjects.Page { PageId = 10, JournalId = null }));
            Assert.AreEqual(0, fakeCommands.UpdateCalls);
        }

        [TestMethod]
        public void PageController_SaveAndUpdate_HaveAuthAttributes_AndReturnExpectedStatusCodes()
        {
            var saveMethod = typeof(PageController).GetMethod(nameof(PageController.Save))!;
            var updateMethod = typeof(PageController).GetMethod(nameof(PageController.Update))!;

            Assert.IsTrue(saveMethod.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(saveMethod.GetCustomAttributes(typeof(AuthenticatedUsersAttribute), true).Any());
            Assert.IsTrue(updateMethod.GetCustomAttributes(typeof(AuthorizeAttribute), true).Any());
            Assert.IsTrue(updateMethod.GetCustomAttributes(typeof(AuthenticatedUsersAttribute), true).Any());

            var fakeQueries = new FakeMeetingQueries();
            var fakeCommands = new FakeJournalCommands(fakeQueries.Pages);
            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2 });
            var pageService = new PageService(fakeQueries, fakeCommands, null!, fakeTreeQueries, Mapper);

            var controller = new PageController(fakeQueries, fakeCommands, pageService, null!, Mapper, null!, null!);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", "owner@example.com")
                    }, "TestAuth"))
                }
            };

            var okSave = controller.Save(new CoreObjects.Page { JournalId = 2, Subject = "Created" });
            Assert.IsInstanceOfType(okSave.Result, typeof(OkObjectResult));

            var forbiddenSave = controller.Save(new CoreObjects.Page { JournalId = 99, Subject = "Denied" });
            Assert.IsInstanceOfType(forbiddenSave.Result, typeof(StatusCodeResult));
            Assert.AreEqual(StatusCodes.Status403Forbidden, ((StatusCodeResult)forbiddenSave.Result!).StatusCode);

            var badRequestSave = controller.Save(new CoreObjects.Page { JournalId = null, Subject = "Invalid" });
            Assert.IsInstanceOfType(badRequestSave.Result, typeof(BadRequestObjectResult));

            var okUpdate = controller.Update(new CoreObjects.Page { PageId = 10, JournalId = 2, Subject = "Updated" });
            Assert.IsInstanceOfType(okUpdate, typeof(OkResult));

            var forbiddenUpdate = controller.Update(new CoreObjects.Page { PageId = 10, JournalId = 99, Subject = "Denied Move" });
            Assert.IsInstanceOfType(forbiddenUpdate, typeof(StatusCodeResult));
            Assert.AreEqual(StatusCodes.Status403Forbidden, ((StatusCodeResult)forbiddenUpdate).StatusCode);

            var notFoundUpdate = controller.Update(new CoreObjects.Page { PageId = 999, JournalId = 2, Subject = "Missing" });
            Assert.IsInstanceOfType(notFoundUpdate, typeof(NotFoundResult));
        }

        [TestMethod]
        public void PageService_SearchPages_FindsMultiWordPolishAndGeneratesSnippet()
        {
            var fakeMeetingQueries = new FakeMeetingQueries();
            fakeMeetingQueries.Pages.Clear();
            fakeMeetingQueries.Pages.AddRange(new[]
            {
                new Database.Objects.Page
                {
                    PageId = 101,
                    JournalId = 2,
                    Subject = "Page",
                    Date = new DateTime(2026, 11, 20),
                    Pinned = false,
                    Deleted = false,
                    PlainText = "Zakupy zimowe\nTrzeba kupić żółw oraz ciepłą kurtkę do szkoły przed wyjazdem."
                },
                new Database.Objects.Page
                {
                    PageId = 102,
                    JournalId = 3,
                    Subject = "Page",
                    Date = new DateTime(2026, 11, 19),
                    Pinned = false,
                    Deleted = false,
                    PlainText = "Archiwalna notatka\nŻółw w archiwum i szkoła."
                },
                new Database.Objects.Page
                {
                    PageId = 103,
                    JournalId = 2,
                    Subject = "Page",
                    Date = new DateTime(2026, 11, 18),
                    Pinned = false,
                    Deleted = true,
                    PlainText = "Usunięta notatka o żółwiu i szkole."
                }
            });

            var fakeTreeQueries = new FakeTreeQueries(ownedJournalIds: new[] { 2, 3 });
            var fakeJournalCommands = new FakeJournalCommands(fakeMeetingQueries.Pages);
            var mapper = Mapper;
            var treeService = new TreeService(fakeTreeQueries, new FakeTreeCommands(fakeTreeQueries.Journals), fakeJournalCommands, null!, fakeMeetingQueries, mapper);
            var pageService = new PageService(fakeMeetingQueries, fakeJournalCommands, treeService, fakeTreeQueries, mapper);

            var activeOnly = pageService.SearchPages("user@test.com", new SearchPagesRequest
            {
                Query = "zolw szkoly",
                IncludeArchived = false,
                Take = 20,
                Skip = 0
            });

            Assert.AreEqual(1, activeOnly.TotalCount);
            Assert.AreEqual(1, activeOnly.Items.Count);
            Assert.AreEqual(101, activeOnly.Items[0].PageId);
            Assert.AreEqual("Zakupy zimowe", activeOnly.Items[0].Title);
            Assert.AreEqual("Active Node", activeOnly.Items[0].Path);
            Assert.IsTrue(activeOnly.Items[0].Snippet.Contains("żółw"));
            Assert.IsFalse(activeOnly.HasMore);

            var withArchived = pageService.SearchPages("user@test.com", new SearchPagesRequest
            {
                Query = "zolw",
                IncludeArchived = true,
                Take = 20,
                Skip = 0
            });
            Assert.AreEqual(2, withArchived.TotalCount);

            var controller = new PageController(fakeMeetingQueries, fakeJournalCommands, pageService, treeService, mapper, null!, null!);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", "user@test.com")
                    }, "TestAuth"))
                }
            };

            var forbiddenSearch = controller.Search(new SearchPagesRequest { Query = "zolw", JournalId = 999 });
            Assert.IsInstanceOfType(forbiddenSearch.Result, typeof(StatusCodeResult));
            Assert.AreEqual(StatusCodes.Status403Forbidden, ((StatusCodeResult)forbiddenSearch.Result).StatusCode);

            var okSearch = controller.Search(new SearchPagesRequest { Query = "zolw", JournalId = 2 });
            Assert.IsInstanceOfType(okSearch.Result, typeof(OkObjectResult));
            var payload = ((OkObjectResult)okSearch.Result).Value as SearchPagesResponse;
            Assert.IsNotNull(payload);
            Assert.AreEqual(1, payload.TotalCount);
        }

        private class FakeMeetingQueries : IMeetingQueries
        {
            public System.Collections.Generic.List<Database.Objects.Page> Pages { get; } = new()
            {
                new Database.Objects.Page { PageId = 10, JournalId = 2, Subject = "Test Page", Deleted = false }
            };

            public System.Collections.Generic.List<Database.Objects.Page> GetPages() => Pages;
            public System.Collections.Generic.List<Database.Objects.Page> GetPages(string email, System.Collections.Generic.List<int> treeNodeIds) => Pages;
            public System.Collections.Generic.List<Database.Objects.Page> GetPagesForVerifiedJournals(System.Collections.Generic.List<int> treeNodeIds, bool fullSync = false) => Pages;
            public Database.Objects.Page GetPage(string email, int id) => Pages.SingleOrDefault(x => x.PageId == id)!;
            public Database.Objects.Page GetPageById(int id) => Pages.SingleOrDefault(x => x.PageId == id)!;
            public Database.Objects.Page GetPageByPublicHash(string publicHash) => null!;
            public System.Collections.Generic.List<Database.Objects.Page> GetPagesByJournalIds(System.Collections.Generic.List<int> journalIds) => new();
            public System.Collections.Generic.List<Database.Objects.Page> GetPagesWithoutPlainText(int count = 1000) => new();

            private static string Norm(string? s)
            {
                if (string.IsNullOrEmpty(s)) return string.Empty;
                var lower = s.ToLowerInvariant().Replace('ł', 'l');
                var decomposed = lower.Normalize(System.Text.NormalizationForm.FormD);
                var sb = new System.Text.StringBuilder(decomposed.Length);
                foreach (var c in decomposed)
                {
                    if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            public (System.Collections.Generic.List<Database.Objects.Page> Items, int TotalCount) SearchPages(
                System.Collections.Generic.List<int> verifiedJournalIds,
                System.Collections.Generic.List<string> tokens,
                int skip,
                int take)
            {
                var matched = Pages
                    .Where(p => !p.Deleted && p.JournalId.HasValue && verifiedJournalIds.Contains(p.JournalId.Value))
                    .Where(p =>
                    {
                        var hay = Norm(p.PlainText) + " " + Norm(p.Subject) + " " + (string.IsNullOrEmpty(p.PlainText) ? Norm(p.Content) : "");
                        return tokens.All(t => hay.Contains(Norm(t), StringComparison.Ordinal));
                    })
                    .OrderByDescending(p => p.Pinned)
                    .ThenByDescending(p => p.Date)
                    .ToList();

                return (matched.Skip(skip).Take(take).ToList(), matched.Count);
            }

            public string GetServerName() => string.Empty;
        }

        private class FakeJournalCommands : IJournalCommands
        {
            private readonly System.Collections.Generic.List<Database.Objects.Page> _pages;
            private int _nextId = 100;
            public int SaveCalls { get; private set; }
            public int UpdateCalls { get; private set; }
            public int DeleteCalls { get; private set; }
            public FakeJournalCommands(System.Collections.Generic.List<Database.Objects.Page> pages) => _pages = pages;
            public Database.Objects.Page Save(Database.Objects.Page meeting)
            {
                SaveCalls++;
                if (meeting.PageId == null)
                {
                    meeting.PageId = _nextId++;
                    _pages.Add(meeting);
                }
                else
                {
                    var idx = _pages.FindIndex(x => x.PageId == meeting.PageId);
                    if (idx >= 0) _pages[idx] = meeting;
                }
                return meeting;
            }
            public void Update(Database.Objects.Page meeting)
            {
                UpdateCalls++;
                var idx = _pages.FindIndex(x => x.PageId == meeting.PageId);
                if (idx >= 0) _pages[idx] = meeting;
            }
            public void Delete(Database.Objects.Page meeting)
            {
                Assert.IsNotNull(meeting);
                DeleteCalls++;
                _pages.RemoveAll(x => x.PageId == meeting.PageId);
            }
            public int Delete(System.Collections.Generic.IEnumerable<int> treeIds) => throw new NotImplementedException();
        }

        private class FakeTreeQueries : ITreeQueries
        {
            private readonly HashSet<int>? _ownedJournalIds;
            public int[]? LastVerifiedTreeIds { get; private set; }

            public FakeTreeQueries(IEnumerable<int>? ownedJournalIds = null)
            {
                _ownedJournalIds = ownedJournalIds != null ? new HashSet<int>(ownedJournalIds) : null;
            }

            public System.Collections.Generic.List<Database.Objects.Journal> Journals { get; } = new()
            {
                new Database.Objects.Journal { JournalId = 1, ParentId = 1, Name = "Root", Deleted = false, Archived = false },
                new Database.Objects.Journal { JournalId = 2, ParentId = 1, Name = "Active Node", Deleted = false, Archived = false },
                new Database.Objects.Journal { JournalId = 3, ParentId = 1, Name = "Archived Node", Deleted = false, Archived = true },
                new Database.Objects.Journal { JournalId = 4, ParentId = 3, Name = "Child Of Archived", Deleted = false, Archived = false }
            };

            public Database.Objects.Journal GetRoot() => Journals.First(x => x.JournalId == 1);
            public System.Collections.Generic.List<Database.Objects.Journal> GetTree(string email, int parentId, bool includeArchived = false)
                => Journals.Where(x => x.ParentId == parentId && x.JournalId != x.ParentId && !x.Deleted && (includeArchived || !x.Archived)).ToList();
            public System.Collections.Generic.List<Database.Objects.Journal> GetUserJournals(string email, bool includeArchived = false)
                => Journals.Where(x => x.JournalId != 1 && !x.Deleted && (includeArchived || !x.Archived)).ToList();
            public System.Collections.Generic.List<Database.Objects.Journal> GetJournalAncestors(int journalId)
            {
                var result = new List<Database.Objects.Journal>();
                int? currentId = journalId;
                while (currentId.HasValue)
                {
                    var node = Journals.SingleOrDefault(x => x.JournalId == currentId.Value && !x.Deleted);
                    if (node == null || node.JournalId == 1 || node.Name == "Root")
                    {
                        break;
                    }
                    result.Add(node);
                    if (!node.ParentId.HasValue || node.ParentId.Value == node.JournalId)
                    {
                        break;
                    }
                    currentId = node.ParentId.Value;
                }
                return result;
            }
            public Database.Objects.Journal GetTreeNode(int id) => Journals.Single(x => x.JournalId == id);
            public bool ValidateOnershipCall(string email, int[] treeIds)
            {
                LastVerifiedTreeIds = treeIds;
                if (_ownedJournalIds == null)
                {
                    return true;
                }
                return treeIds.All(id => _ownedJournalIds.Contains(id));
            }
            public Database.Objects.Journal GetJournalByPublicHash(string publicHash) => null!;
            public System.Collections.Generic.List<Database.Objects.Journal> GetChildJournals(int parentId, bool includeArchived = false) => new();
            public string GetJournalPath(int journalId) => GetJournalPaths(new[] { journalId }).TryGetValue(journalId, out var p) ? p : string.Empty;
            public System.Collections.Generic.Dictionary<int, string> GetJournalPaths(System.Collections.Generic.IEnumerable<int> journalIds)
            {
                var result = new Dictionary<int, string>();
                foreach (var id in journalIds.Distinct())
                {
                    var ancestors = GetJournalAncestors(id);
                    ancestors.Reverse();
                    result[id] = string.Join(" / ", ancestors.Select(a => a.Name));
                }
                return result;
            }
            public System.Collections.Generic.List<int> GetFlatChildsIdPublic(int parentId, bool includeArchived = false) => new();
        }

        private class FakeTreeCommands : ITreeCommands
        {
            private readonly System.Collections.Generic.List<Database.Objects.Journal> _journals;
            public FakeTreeCommands(System.Collections.Generic.List<Database.Objects.Journal> journals) => _journals = journals;
            public Database.Objects.Journal AddTreeNode(int parentId, string name) => throw new NotImplementedException();
            public int Delete(System.Collections.Generic.IEnumerable<int> treeIds) => throw new NotImplementedException();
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
            public Database.Objects.Journal ArchiveJournal(int journalId, bool archived = true)
            {
                var j = _journals.Single(x => x.JournalId == journalId);
                j.Archived = archived;
                return j;
            }
        }
    }
}