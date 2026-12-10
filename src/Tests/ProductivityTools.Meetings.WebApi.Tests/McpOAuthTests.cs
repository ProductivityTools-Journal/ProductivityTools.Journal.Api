using AutoMapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ProductivityTools.Journal.WebApi.Controllers;
using ProductivityTools.Journal.WebApi.Mcp;
using ProductivityTools.Journal.WebApi.OAuth;
using ProductivityTools.Meetings.Database.Objects;
using ProductivityTools.Meetings.Services;
using ProductivityTools.Meetings.WebApi.AutoMapper;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.Meetings.WebApi.Tests
{
    [TestClass]
    public class McpOAuthTests
    {
        private static readonly IMapper Mapper = new MapperConfiguration(cfg =>
        {
            cfg.AddMaps(typeof(PageProfile).Assembly, typeof(TreeService).Assembly);
        }).CreateMapper();

        [TestMethod]
        public async Task FullOAuth21Flow_SecuresMcpEndpoint_EnforcesPkceScopesAndRefreshRotation()
        {
            var store = new InMemoryOAuthStore();
            var meetingQueries = new TestMeetingQueries();
            var journalCommands = new TestJournalCommands(meetingQueries.Pages);
            var treeQueries = new TestTreeQueries();
            var treeCommands = new TestTreeCommands(treeQueries.Journals);
            var treeService = new TreeService(treeQueries, treeCommands, journalCommands, new NoopPermissionCommands(), meetingQueries, Mapper);
            var pageService = new PageService(meetingQueries, journalCommands, treeService, treeQueries, Mapper);

            string issuer = "http://127.0.0.1";
            WebApplication? app = null;

            try
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.UseUrls("http://127.0.0.1:0");

                var config = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Journal:PublicBaseUrl"] = "https://journal.productivitytools.top",
                        ["Mcp:AllowAnonymous"] = "false",
                        ["OAuth:Issuer"] = "https://journal-api.productivitytools.top",
                        ["OAuth:Resource"] = "https://journal-api.productivitytools.top/mcp",
                        ["OAuth:SigningKey"] = "unit-test-super-secret-signing-key-32bytes!!"
                    })
                    .Build();

                builder.Services.AddSingleton<IConfiguration>(config);
                builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
                builder.Services.AddSingleton<IOAuthStore>(store);
                builder.Services.AddSingleton<IOAuthSigningKeyProvider, OAuthSigningKeyProvider>();
                builder.Services.AddHttpClient(McpClientResolver.HttpClientName);
                builder.Services.AddScoped<IMcpClientResolver, McpClientResolver>();
                builder.Services.AddScoped<McpOAuthService>();
                builder.Services.AddSingleton<IMeetingQueries>(meetingQueries);
                builder.Services.AddSingleton<IJournalCommands>(journalCommands);
                builder.Services.AddSingleton<ITreeQueries>(treeQueries);
                builder.Services.AddSingleton<ITreeCommands>(treeCommands);
                builder.Services.AddSingleton<IPageService>(pageService);
                builder.Services.AddSingleton<ITreeService>(treeService);
                builder.Services.AddScoped<IMcpUserContext, HttpContextMcpUserContext>();

                builder.Services.AddControllers()
                    .AddApplicationPart(typeof(OAuthController).Assembly);

                builder.Services.AddCors(o =>
                {
                    o.AddPolicy("McpPublicCors", p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader().WithExposedHeaders("WWW-Authenticate"));
                });

                // Fake Firebase JWT scheme for /oauth/approve + real McpOAuth JWT scheme for /mcp
                builder.Services
                    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddScheme<AuthenticationSchemeOptions, FakeFirebaseAuthHandler>(JwtBearerDefaults.AuthenticationScheme, _ => { })
                    .AddJwtBearer(OAuthConstants.McpAuthenticationScheme, _ => { });

                builder.Services.AddOptions<JwtBearerOptions>(OAuthConstants.McpAuthenticationScheme)
                    .Configure<IOAuthSigningKeyProvider>((options, keyProvider) =>
                    {
                        options.MapInboundClaims = false;
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidateIssuer = true,
                            ValidIssuer = "https://journal-api.productivitytools.top",
                            ValidateAudience = true,
                            ValidAudiences = new[]
                            {
                                "https://journal-api.productivitytools.top/mcp",
                                "https://journal-api.productivitytools.top"
                            },
                            ValidateIssuerSigningKey = true,
                            IssuerSigningKeyResolver = (t, st, kid, p) => keyProvider.GetValidationKeys(),
                            ValidateLifetime = true,
                            ClockSkew = TimeSpan.FromSeconds(5)
                        };
                        options.Events = new JwtBearerEvents
                        {
                            OnChallenge = ctx =>
                            {
                                ctx.HandleResponse();
                                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                ctx.Response.Headers["WWW-Authenticate"] =
                                    "Bearer resource_metadata=\"https://journal-api.productivitytools.top/.well-known/oauth-protected-resource\", scope=\"mcp:read mcp:write\"";
                                return Task.CompletedTask;
                            }
                        };
                    });

                builder.Services.AddAuthorization(options =>
                {
                    options.AddPolicy(OAuthConstants.McpAuthorizationPolicy, policy =>
                    {
                        policy.AddAuthenticationSchemes(OAuthConstants.McpAuthenticationScheme);
                        policy.RequireAuthenticatedUser();
                    });
                });

                builder.Services
                    .AddMcpServer(o => o.ServerInfo = new Implementation { Name = "PTJournal", Version = "1.0.0" })
                    .WithHttpTransport(o => o.Stateless = true)
                    .WithToolsFromAssembly(typeof(JournalMcpTools).Assembly);

                app = builder.Build();
                app.UseRouting();
                app.UseCors("McpPublicCors");
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapControllers();
                app.MapMcp("/mcp")
                    .RequireCors("McpPublicCors")
                    .RequireAuthorization(OAuthConstants.McpAuthorizationPolicy);

                await app.StartAsync();

                issuer = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                using var client = new HttpClient(handler) { BaseAddress = new Uri(issuer) };

                // 1. Unauthenticated /mcp MUST return 401 + RFC 9728 WWW-Authenticate
                var unauthResp = await PostMcpRawAsync(client, null, new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } });
                Assert.AreEqual(HttpStatusCode.Unauthorized, unauthResp.StatusCode);
                var wwwAuth = unauthResp.Headers.WwwAuthenticate.ToString();
                Assert.IsTrue(wwwAuth.Contains("resource_metadata=\"https://journal-api.productivitytools.top/.well-known/oauth-protected-resource\""), wwwAuth);

                // 2. Discovery metadata endpoints
                var prmJson = await client.GetStringAsync("/.well-known/oauth-protected-resource");
                using (var doc = JsonDocument.Parse(prmJson))
                {
                    Assert.AreEqual("https://journal-api.productivitytools.top/mcp", doc.RootElement.GetProperty("resource").GetString());
                    Assert.AreEqual("https://journal-api.productivitytools.top", doc.RootElement.GetProperty("authorization_servers")[0].GetString());
                }

                var asmJson = await client.GetStringAsync("/.well-known/oauth-authorization-server");
                using (var doc = JsonDocument.Parse(asmJson))
                {
                    Assert.AreEqual("https://journal-api.productivitytools.top/oauth/authorize", doc.RootElement.GetProperty("authorization_endpoint").GetString());
                    Assert.AreEqual("https://journal-api.productivitytools.top/oauth/token", doc.RootElement.GetProperty("token_endpoint").GetString());
                    Assert.AreEqual("https://journal-api.productivitytools.top/oauth/register", doc.RootElement.GetProperty("registration_endpoint").GetString());
                    Assert.IsTrue(doc.RootElement.GetProperty("client_id_metadata_document_supported").GetBoolean());
                }

                // 3. DCR rejects unsafe non-HTTPS non-loopback redirect URI
                var badRegResp = await client.PostAsync("/oauth/register",
                    new StringContent(JsonSerializer.Serialize(new { client_name = "Evil", redirect_uris = new[] { "http://evil.example.com/cb" } }), Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.BadRequest, badRegResp.StatusCode);

                // 4. DCR succeeds for Jetski + Claude + loopback redirect URIs
                var regResp = await client.PostAsync("/oauth/register",
                    new StringContent(JsonSerializer.Serialize(new
                    {
                        client_name = "Jetski Test",
                        redirect_uris = new[]
                        {
                            "https://antigravity.google/oauth-callback",
                            "https://claude.ai/api/mcp/auth_callback",
                            "http://127.0.0.1/callback"
                        }
                    }), Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.Created, regResp.StatusCode);
                string clientId;
                using (var regDoc = JsonDocument.Parse(await regResp.Content.ReadAsStringAsync()))
                {
                    clientId = regDoc.RootElement.GetProperty("client_id").GetString()!;
                    Assert.IsTrue(clientId.StartsWith("ptj_client_"));
                }

                // 5. GET /oauth/authorize redirects to PTJournal.Web /oauth/consent
                var codeVerifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk-extra-entropy-12345";
                var codeChallenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
                var redirectUri = "https://antigravity.google/oauth-callback";

                var authResp = await client.GetAsync(
                    $"/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=mcp:read%20mcp:write&state=st-99&code_challenge={Uri.EscapeDataString(codeChallenge)}&code_challenge_method=S256&resource={Uri.EscapeDataString("https://journal-api.productivitytools.top/mcp")}");
                Assert.AreEqual(HttpStatusCode.Redirect, authResp.StatusCode);
                var consentLocation = authResp.Headers.Location!.OriginalString;
                Assert.IsTrue(consentLocation.StartsWith("https://journal.productivitytools.top/oauth/consent?"), consentLocation);
                Assert.IsTrue(consentLocation.Contains("client_name=Jetski%20Test"), consentLocation);

                // 6. POST /oauth/approve with authenticated Firebase user (pwujczyk@gmail.com)
                using var approveReq = new HttpRequestMessage(HttpMethod.Post, "/oauth/approve")
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        client_id = clientId,
                        redirect_uri = redirectUri,
                        scope = "mcp:read mcp:write",
                        state = "st-99",
                        code_challenge = codeChallenge,
                        code_challenge_method = "S256",
                        resource = "https://journal-api.productivitytools.top/mcp"
                    }), Encoding.UTF8, "application/json")
                };
                approveReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fake-firebase:pwujczyk@gmail.com");
                var approveResp = await client.SendAsync(approveReq);
                Assert.AreEqual(HttpStatusCode.OK, approveResp.StatusCode);

                string authCode;
                using (var doc = JsonDocument.Parse(await approveResp.Content.ReadAsStringAsync()))
                {
                    var cbUrl = new Uri(doc.RootElement.GetProperty("redirectUrl").GetString()!);
                    Assert.AreEqual("antigravity.google", cbUrl.Host);
                    var qs = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(cbUrl.Query);
                    Assert.AreEqual("st-99", qs["state"].ToString());
                    authCode = qs["code"].ToString();
                    Assert.IsTrue(authCode.StartsWith("ptj_code_"));
                }

                // 7. Wrong PKCE verifier fails (and consumes single-use code!)
                var badVerifierResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = authCode,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = "wrong-verifier-with-enough-length-000000000000000000000"
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, badVerifierResp.StatusCode);

                // Issue fresh code for happy-path token exchange
                using var approveReq2 = new HttpRequestMessage(HttpMethod.Post, "/oauth/approve")
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        client_id = clientId,
                        redirect_uri = redirectUri,
                        scope = "mcp:read mcp:write",
                        state = "st-100",
                        code_challenge = codeChallenge,
                        code_challenge_method = "S256",
                        resource = "https://journal-api.productivitytools.top/mcp"
                    }), Encoding.UTF8, "application/json")
                };
                approveReq2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fake-firebase:pwujczyk@gmail.com");
                var approveResp2 = await client.SendAsync(approveReq2);
                string authCode2;
                using (var doc = JsonDocument.Parse(await approveResp2.Content.ReadAsStringAsync()))
                {
                    var cbUrl = new Uri(doc.RootElement.GetProperty("redirectUrl").GetString()!);
                    authCode2 = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(cbUrl.Query)["code"].ToString();
                }

                // 8. Valid PKCE exchange returns access_token + refresh_token
                var tokenResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = authCode2,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = codeVerifier
                }));
                Assert.AreEqual(HttpStatusCode.OK, tokenResp.StatusCode);
                string accessToken;
                string refreshToken;
                using (var doc = JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync()))
                {
                    accessToken = doc.RootElement.GetProperty("access_token").GetString()!;
                    refreshToken = doc.RootElement.GetProperty("refresh_token").GetString()!;
                    Assert.AreEqual("Bearer", doc.RootElement.GetProperty("token_type").GetString());
                    Assert.AreEqual("mcp:read mcp:write", doc.RootElement.GetProperty("scope").GetString());
                }

                // Replaying same authCode2 MUST fail
                var replayResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = authCode2,
                    ["redirect_uri"] = redirectUri,
                    ["client_id"] = clientId,
                    ["code_verifier"] = codeVerifier
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, replayResp.StatusCode);

                // 9. Authorized /mcp call succeeds for read AND write
                var createResp = await PostMcpRawAsync(client, accessToken, new
                {
                    jsonrpc = "2.0",
                    id = 10,
                    method = "tools/call",
                    @params = new
                    {
                        name = "ptjournal_create_note",
                        arguments = new { journalId = 2, title = "Autoryzowana notatka", markdown = "Działa OAuth 2.1!" }
                    }
                });
                Assert.AreEqual(HttpStatusCode.OK, createResp.StatusCode);
                var createBody = await createResp.Content.ReadAsStringAsync();
                Assert.IsTrue(createBody.Contains("Autoryzowana notatka"), createBody);
                Assert.AreEqual("pwujczyk@gmail.com", treeQueries.LastValidatedEmail);

                // 10. Refresh token rotation: narrow to read-only (mcp:read)
                var refreshResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = clientId,
                    ["scope"] = "mcp:read"
                }));
                Assert.AreEqual(HttpStatusCode.OK, refreshResp.StatusCode);
                string readOnlyAccessToken;
                string rotatedRefreshToken;
                using (var doc = JsonDocument.Parse(await refreshResp.Content.ReadAsStringAsync()))
                {
                    readOnlyAccessToken = doc.RootElement.GetProperty("access_token").GetString()!;
                    rotatedRefreshToken = doc.RootElement.GetProperty("refresh_token").GetString()!;
                    Assert.AreEqual("mcp:read", doc.RootElement.GetProperty("scope").GetString());
                }

                // Old refresh token MUST be rejected after rotation
                var reusedRefreshResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = clientId
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, reusedRefreshResp.StatusCode);

                // Read-only token allows ptjournal_get_tree, blocks ptjournal_create_note
                var roTreeResp = await PostMcpRawAsync(client, readOnlyAccessToken, new
                {
                    jsonrpc = "2.0",
                    id = 11,
                    method = "tools/call",
                    @params = new { name = "ptjournal_get_tree", arguments = new { } }
                });
                Assert.AreEqual(HttpStatusCode.OK, roTreeResp.StatusCode);
                Assert.IsTrue((await roTreeResp.Content.ReadAsStringAsync()).Contains("Praca"));

                var roWriteResp = await PostMcpRawAsync(client, readOnlyAccessToken, new
                {
                    jsonrpc = "2.0",
                    id = 12,
                    method = "tools/call",
                    @params = new
                    {
                        name = "ptjournal_create_note",
                        arguments = new { journalId = 2, title = "Blocked", markdown = "Should fail" }
                    }
                });
                var roWriteBody = await roWriteResp.Content.ReadAsStringAsync();
                Assert.IsTrue(roWriteBody.Contains("\"isError\":true") || roWriteBody.Contains("mcp:write"), roWriteBody);

                // 11. Revoke rotated refresh token -> subsequent refresh fails
                var revokeResp = await client.PostAsync("/oauth/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["token"] = rotatedRefreshToken
                }));
                Assert.AreEqual(HttpStatusCode.OK, revokeResp.StatusCode);

                var afterRevokeResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = rotatedRefreshToken,
                    ["client_id"] = clientId
                }));
                Assert.AreEqual(HttpStatusCode.BadRequest, afterRevokeResp.StatusCode);
            }
            finally
            {
                if (app != null)
                {
                    await app.StopAsync();
                    await app.DisposeAsync();
                }
            }
        }

        private static async Task<HttpResponseMessage> PostMcpRawAsync(HttpClient client, string? bearerToken, object payload)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            if (!string.IsNullOrWhiteSpace(bearerToken))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            }
            return await client.SendAsync(req);
        }

        private sealed class FakeFirebaseAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
        {
            public FakeFirebaseAuthHandler(
                IOptionsMonitor<AuthenticationSchemeOptions> options,
                ILoggerFactory logger,
                UrlEncoder encoder)
                : base(options, logger, encoder) { }

            protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            {
                var header = Request.Headers["Authorization"].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer fake-firebase:", StringComparison.Ordinal))
                {
                    return Task.FromResult(AuthenticateResult.NoResult());
                }

                var email = header.Substring("Bearer fake-firebase:".Length);
                var claims = new[]
                {
                    new Claim("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress", email)
                };
                var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
            }
        }

        private sealed class InMemoryOAuthStore : IOAuthStore
        {
            private readonly ConcurrentDictionary<string, OAuthSigningKey> _keys = new();
            private readonly ConcurrentDictionary<string, OAuthClient> _clients = new();
            private readonly ConcurrentDictionary<string, OAuthAuthorizationCode> _codes = new();
            private readonly ConcurrentDictionary<string, OAuthRefreshToken> _refreshTokens = new();

            public Task<List<OAuthSigningKey>> GetActiveSigningKeysAsync(CancellationToken ct = default)
                => Task.FromResult(_keys.Values.Where(k => k.IsActive).OrderByDescending(k => k.CreatedAt).ToList());

            public Task SaveSigningKeyAsync(OAuthSigningKey key, CancellationToken ct = default)
            {
                _keys[key.KeyId] = key;
                return Task.CompletedTask;
            }

            public Task<OAuthClient> GetClientAsync(string clientId, CancellationToken ct = default)
                => Task.FromResult(_clients.TryGetValue(clientId, out var c) ? c : null!);

            public Task SaveClientAsync(OAuthClient client, CancellationToken ct = default)
            {
                _clients[client.ClientId] = client;
                return Task.CompletedTask;
            }

            public Task SaveAuthorizationCodeAsync(OAuthAuthorizationCode code, CancellationToken ct = default)
            {
                _codes[code.CodeHash] = code;
                return Task.CompletedTask;
            }

            public Task<OAuthAuthorizationCode> ConsumeAuthorizationCodeAsync(string codeHash, DateTime utcNow, CancellationToken ct = default)
            {
                if (!_codes.TryGetValue(codeHash, out var code))
                {
                    return Task.FromResult<OAuthAuthorizationCode>(null!);
                }
                lock (code)
                {
                    if (code.UsedAt != null || code.ExpiresAt <= utcNow)
                    {
                        return Task.FromResult<OAuthAuthorizationCode>(null!);
                    }
                    code.UsedAt = utcNow;
                    return Task.FromResult(code);
                }
            }

            public Task SaveRefreshTokenAsync(OAuthRefreshToken token, CancellationToken ct = default)
            {
                _refreshTokens[token.TokenHash] = token;
                return Task.CompletedTask;
            }

            public Task<OAuthRefreshToken> GetRefreshTokenAsync(string tokenHash, CancellationToken ct = default)
                => Task.FromResult(_refreshTokens.TryGetValue(tokenHash, out var t) ? t : null!);

            public Task RevokeRefreshTokenAsync(string tokenHash, DateTime utcNow, CancellationToken ct = default)
            {
                if (_refreshTokens.TryGetValue(tokenHash, out var t) && t.RevokedAt == null)
                {
                    t.RevokedAt = utcNow;
                }
                return Task.CompletedTask;
            }
        }

        private sealed class TestMeetingQueries : IMeetingQueries
        {
            public List<Page> Pages { get; } = new();
            public List<Page> GetPages() => Pages;
            public List<Page> GetPages(string email, List<int> treeNodeId) => Pages;
            public List<Page> GetPagesForVerifiedJournals(List<int> treeNodeId, bool fullSync = false) => Pages;
            public Page GetPage(string email, int id) => Pages.SingleOrDefault(p => p.PageId == id)!;
            public Page GetPageById(int id) => Pages.SingleOrDefault(p => p.PageId == id)!;
            public Page GetPageByPublicHash(string publicHash) => null!;
            public List<Page> GetPagesByJournalIds(List<int> journalIds) => Pages;
            public List<Page> GetPagesWithoutPlainText(int count = 1000) => new();
            public string GetServerName() => "TEST\\SQL2022";
            public (List<Page> Items, int TotalCount) SearchPages(List<int> verifiedJournalIds, List<string> tokens, int skip, int take) => (new List<Page>(), 0);
        }

        private sealed class TestJournalCommands : IJournalCommands
        {
            private readonly List<Page> _pages;
            private int _nextId = 200;
            public TestJournalCommands(List<Page> pages) => _pages = pages;
            public Page Save(Page meeting)
            {
                meeting.PageId ??= _nextId++;
                _pages.Add(meeting);
                return meeting;
            }
            public void Update(Page meeting) { }
            public void Delete(Page meeting) { }
            public int Delete(IEnumerable<int> treeIds) => 0;
        }

        private sealed class TestTreeQueries : ITreeQueries
        {
            public string? LastValidatedEmail { get; private set; }
            public List<Meetings.Database.Objects.Journal> Journals { get; } = new()
            {
                new Meetings.Database.Objects.Journal { JournalId = 1, ParentId = 1, Name = "Root", Deleted = false },
                new Meetings.Database.Objects.Journal { JournalId = 2, ParentId = 1, Name = "Praca", Deleted = false }
            };

            public Meetings.Database.Objects.Journal GetRoot() => Journals[0];
            public List<Meetings.Database.Objects.Journal> GetTree(string email, int parentId, bool includeArchived = false) => Journals.Skip(1).ToList();
            public List<Meetings.Database.Objects.Journal> GetUserJournals(string email, bool includeArchived = false) => Journals.Skip(1).ToList();
            public List<Meetings.Database.Objects.Journal> GetJournalAncestors(int journalId) => new();
            public List<Meetings.Database.Objects.Journal> GetChildJournals(int parentId, bool includeArchived = false) => new();
            public List<int> GetFlatChildsIdPublic(int parentId, bool includeArchived = false) => new();
            public Meetings.Database.Objects.Journal GetTreeNode(int id) => Journals.FirstOrDefault(j => j.JournalId == id)!;
            public bool ValidateOnershipCall(string email, int[] treeIds)
            {
                LastValidatedEmail = email;
                return true;
            }
            public Meetings.Database.Objects.Journal GetJournalByPublicHash(string publicHash) => null!;
            public string GetJournalPath(int journalId) => Journals.FirstOrDefault(j => j.JournalId == journalId)?.Name ?? string.Empty;
            public Dictionary<int, string> GetJournalPaths(IEnumerable<int> journalIds) => journalIds.Distinct().ToDictionary(id => id, GetJournalPath);
        }

        private sealed class TestTreeCommands : ITreeCommands
        {
            private readonly List<Meetings.Database.Objects.Journal> _journals;
            public TestTreeCommands(List<Meetings.Database.Objects.Journal> journals) => _journals = journals;
            public Meetings.Database.Objects.Journal AddTreeNode(int parentId, string name) => new() { JournalId = 99, ParentId = parentId, Name = name };
            public int Delete(IEnumerable<int> treeIds) => 0;
            public void Move(int sourceId, int targetId) { }
            public Meetings.Database.Objects.Journal RenameJournal(int journalId, string newName) => null!;
            public int? CheckIfTreeNodeExists(int parentId, string name) => null;
            public string GetPublicHash(int journalId) => "h";
            public Meetings.Database.Objects.Journal SetInboxName(int journalId, string inboxName) => null!;
            public Meetings.Database.Objects.Journal RemoveInboxName(int journalId) => null!;
            public Meetings.Database.Objects.Journal SetGetTaskInbox(int journalId, int getTaskInboxElementId, string getTaskInboxName) => null!;
            public Meetings.Database.Objects.Journal RemoveGetTaskInbox(int journalId) => null!;
            public Meetings.Database.Objects.Journal UpdateGetTaskInboxName(int journalId, string getTaskInboxName) => null!;
            public Meetings.Database.Objects.Journal ArchiveJournal(int journalId, bool archived = true) => null!;
        }

        private sealed class NoopPermissionCommands : IPermissionCommands
        {
            public void AddOwner(int userId, int treeId) { }
        }
    }
}
