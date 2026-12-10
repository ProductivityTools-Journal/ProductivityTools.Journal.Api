using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using System;
using System.Linq;
using System.Security.Claims;

namespace ProductivityTools.Journal.WebApi.Mcp
{
    public interface IMcpUserContext
    {
        string GetUserEmail();
    }

    public class HttpContextMcpUserContext : IMcpUserContext
    {
        private const string EmailClaimType = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress";

        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly IConfiguration _configuration;

        public HttpContextMcpUserContext(IHttpContextAccessor httpContextAccessor, IConfiguration configuration)
        {
            _httpContextAccessor = httpContextAccessor;
            _configuration = configuration;
        }

        public string GetUserEmail()
        {
            var user = _httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
            {
                var email = user.Claims.FirstOrDefault(c =>
                    c.Type == EmailClaimType ||
                    c.Type == ClaimTypes.Email ||
                    c.Type == "email")?.Value;

                if (!string.IsNullOrWhiteSpace(email))
                {
                    return email;
                }
            }

            bool allowAnonymous = _configuration.GetValue<bool>("Mcp:AllowAnonymous", true);
            if (allowAnonymous)
            {
                var defaultEmail = _configuration["Mcp:DefaultUserEmail"];
                if (!string.IsNullOrWhiteSpace(defaultEmail))
                {
                    return defaultEmail;
                }
            }

            throw new UnauthorizedAccessException("Authenticated user email is required to call PTJournal MCP tools.");
        }
    }
}
