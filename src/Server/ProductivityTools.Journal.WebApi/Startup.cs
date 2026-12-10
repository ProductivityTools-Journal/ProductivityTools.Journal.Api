using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using AutoMapper;
using Firebase.Auth;
using Firebase.Auth.Providers;
using FirebaseAdmin;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Logging;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Protocol;
using ProductivityTools.Journal.WebApi.Mcp;
using ProductivityTools.Journal.WebApi.OAuth;
using ProductivityTools.Journal.WebApi.Services;
using ProductivityTools.Meetings.Services;
using ProductivityTools.Meetings.WebApi.Controllers;
using ProducvitityTools.Meetings.Commands;
using ProducvitityTools.Meetings.Queries;

namespace ProductivityTools.Meetings.WebApi
{
    public class Startup
    {
        readonly string MyAllowSpecificOrigins = "_myAllowSpecificOrigins";

        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public IConfiguration Configuration { get; }

        // This method gets called by the runtime. Use this method to add services to the container.
        public void ConfigureServices(IServiceCollection services)
        {
            IdentityModelEventSource.ShowPII = true;
            services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

            services.AddControllers();
            services.ConfigureServicesTreeService();
            services.ConfigureServicesQueries();
            services.ConfigureServicesCommands();

            services.AddHttpClient<IGetTaskClient, GetTaskClient>((sp, client) =>
            {
                var config = sp.GetRequiredService<IConfiguration>();
                var baseUrl = config["GetTask3:BaseUrl"];
                if (string.IsNullOrWhiteSpace(baseUrl))
                {
                    baseUrl = "http://localhost:8009/api/";
                }
                if (!baseUrl.EndsWith("/"))
                {
                    baseUrl += "/";
                }
                client.BaseAddress = new Uri(baseUrl);
                client.Timeout = TimeSpan.FromSeconds(10);
            });

            services.AddHttpClient(McpClientResolver.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("PTJournal-McpOAuth/1.0");
            });

            services.AddScoped<IOAuthStore, EfOAuthStore>();
            services.AddSingleton<IOAuthSigningKeyProvider, OAuthSigningKeyProvider>();
            services.AddScoped<IMcpClientResolver, McpClientResolver>();
            services.AddScoped<McpOAuthService>();

            services.AddAutoMapper(AppDomain.CurrentDomain.GetAssemblies());
            if (FirebaseApp.DefaultInstance == null)
            {
                FirebaseApp.Create();
            }

            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.Authority = "https://securetoken.google.com/ptprojectsweb";
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = "https://securetoken.google.com/ptprojectsweb",
                    ValidateAudience = true,
                    ValidAudience = "ptprojectsweb",
                    ValidateLifetime = true
                };
            })
            .AddJwtBearer(OAuthConstants.McpAuthenticationScheme, _ => { });

            services.AddOptions<JwtBearerOptions>(OAuthConstants.McpAuthenticationScheme)
                .Configure<IOAuthSigningKeyProvider, IConfiguration>((options, keyProvider, config) =>
                {
                    var configuredIssuer = config["OAuth:Issuer"]?.TrimEnd('/');
                    var configuredResource = config["OAuth:Resource"]?.TrimEnd('/');
                    var validIssuers = string.IsNullOrWhiteSpace(configuredIssuer)
                        ? new[] { "https://journal-api.productivitytools.top" }
                        : new[] { configuredIssuer };
                    var validAudiences = new List<string>();
                    if (!string.IsNullOrWhiteSpace(configuredResource))
                    {
                        validAudiences.Add(configuredResource);
                    }
                    if (!string.IsNullOrWhiteSpace(configuredIssuer))
                    {
                        validAudiences.Add(configuredIssuer);
                        if (string.IsNullOrWhiteSpace(configuredResource))
                        {
                            validAudiences.Add($"{configuredIssuer}/mcp");
                        }
                    }

                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuers = validIssuers,
                        ValidateAudience = validAudiences.Count > 0,
                        ValidAudiences = validAudiences,
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKeyResolver = (token, securityToken, kid, parameters) => keyProvider.GetValidationKeys(),
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromSeconds(30)
                    };
                    options.Events = new JwtBearerEvents
                    {
                        OnChallenge = context =>
                        {
                            context.HandleResponse();
                            var req = context.Request;
                            var origin = $"{req.Scheme}://{req.Host}";
                            var issuer = string.IsNullOrWhiteSpace(configuredIssuer) ? origin : configuredIssuer;
                            var metadataUrl = $"{issuer}/.well-known/oauth-protected-resource";
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            context.Response.Headers["WWW-Authenticate"] =
                                $"Bearer resource_metadata=\"{metadataUrl}\", scope=\"{OAuthConstants.DefaultScope}\"";
                            return Task.CompletedTask;
                        }
                    };
                });

            services.AddAuthorization(options =>
            {
                options.AddPolicy(OAuthConstants.McpAuthorizationPolicy, policy =>
                {
                    policy.AddAuthenticationSchemes(OAuthConstants.McpAuthenticationScheme);
                    policy.RequireAuthenticatedUser();
                });
            });

            services.AddScoped<IMcpUserContext, HttpContextMcpUserContext>();
            services.AddMcpServer(options =>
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
            .WithToolsFromAssembly();

            services.AddCors(options =>
            {
                options.AddPolicy(MyAllowSpecificOrigins,
                builder =>
                {
                    builder.WithOrigins("http://localhost:3000", "https://meetingsweb.z13.web.core.windows.net",
                        "https://ptservicestatus-309299231472.us-central1.run.app",
                        "https://pt-journal-temp.web.app",
                        "https://pt-journal.web.app",
                        "https://journal.productivitytools.top",
                         "https://pt-service-status-93484780890.us-central1.run.app",
        "https://service-status.productivitytools.top").AllowAnyMethod().AllowAnyHeader();
                });

                options.AddPolicy("McpPublicCors", builder =>
                {
                    builder
                        .AllowAnyOrigin()
                        .AllowAnyMethod()
                        .AllowAnyHeader()
                        .WithExposedHeaders("WWW-Authenticate", "Mcp-Session-Id");
                });
            });
        }
          
        // This method gets called by the runtime. Use this method to configure the HTTP request  pipeline.
        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            var forwardedHeadersOptions = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
            };
            forwardedHeadersOptions.KnownNetworks.Clear();
            forwardedHeadersOptions.KnownProxies.Clear();
            app.UseForwardedHeaders(forwardedHeadersOptions);

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }
            app.UseHttpsRedirection();

            app.UseRouting();
            app.UseCors(MyAllowSpecificOrigins);
            app.UseAuthentication();
            app.UseAuthorization();

            var allowAnonymousMcp = Configuration.GetValue<bool>("Mcp:AllowAnonymous", false);

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                var mcpEndpoint = endpoints.MapMcp("/mcp").RequireCors("McpPublicCors");
                if (!allowAnonymousMcp)
                {
                    mcpEndpoint.RequireAuthorization(OAuthConstants.McpAuthorizationPolicy);
                }
            });
        }
    }
}
