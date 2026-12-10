using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ProductivityTools.Journal.WebApi.OAuth;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.Journal.WebApi.Controllers
{
    [ApiController]
    [Route("oauth")]
    public sealed class OAuthController : JlController
    {
        private readonly McpOAuthService _oauthService;

        public OAuthController(McpOAuthService oauthService)
        {
            _oauthService = oauthService;
        }

        [HttpPost("register")]
        [AllowAnonymous]
        [EnableCors("McpPublicCors")]
        public async Task<IActionResult> Register(
            [FromBody] DynamicClientRegistrationRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var response = await _oauthService.RegisterClientAsync(request, cancellationToken);
                return StatusCode(StatusCodes.Status201Created, response);
            }
            catch (OAuthException ex)
            {
                return OAuthError(ex);
            }
        }

        [HttpGet("authorize")]
        [AllowAnonymous]
        public async Task<IActionResult> Authorize(
            [FromQuery(Name = "response_type")] string responseType,
            [FromQuery(Name = "client_id")] string clientId,
            [FromQuery(Name = "redirect_uri")] string redirectUri,
            [FromQuery(Name = "scope")] string scope,
            [FromQuery(Name = "state")] string state,
            [FromQuery(Name = "code_challenge")] string codeChallenge,
            [FromQuery(Name = "code_challenge_method")] string codeChallengeMethod,
            [FromQuery(Name = "resource")] string resource,
            CancellationToken cancellationToken)
        {
            try
            {
                var validated = await _oauthService.ValidateAuthorizeRequestAsync(
                    new OAuthAuthorizeParams
                    {
                        ResponseType = responseType,
                        ClientId = clientId,
                        RedirectUri = redirectUri,
                        Scope = scope,
                        State = state,
                        CodeChallenge = codeChallenge,
                        CodeChallengeMethod = codeChallengeMethod,
                        Resource = resource
                    },
                    GetRequestOrigin(),
                    cancellationToken);

                var consentBaseUrl = _oauthService.GetConsentBaseUrl();
                var query = new Dictionary<string, string>
                {
                    ["client_id"] = validated.Client.ClientId,
                    ["client_name"] = validated.Client.ClientName,
                    ["redirect_uri"] = validated.RedirectUri,
                    ["scope"] = validated.Scope,
                    ["state"] = validated.State ?? string.Empty,
                    ["code_challenge"] = validated.CodeChallenge,
                    ["code_challenge_method"] = validated.CodeChallengeMethod,
                    ["resource"] = validated.Resource
                };

                var qs = string.Join("&", query
                    .Where(kv => !string.IsNullOrEmpty(kv.Value))
                    .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));

                return Redirect($"{consentBaseUrl}/oauth/consent?{qs}");
            }
            catch (OAuthException ex)
            {
                // Per OAuth 2.1 §4.1.2.1: do not redirect on invalid client_id or redirect_uri
                return OAuthError(ex);
            }
        }

        [HttpPost("approve")]
        [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
        [AuthenticatedUsers]
        public async Task<IActionResult> Approve(
            [FromBody] OAuthApproveRequest request,
            CancellationToken cancellationToken)
        {
            try
            {
                var redirectUrl = await _oauthService.ApproveAuthorizationAsync(
                    UserEmail,
                    request,
                    GetRequestOrigin(),
                    cancellationToken);

                return Ok(new { redirectUrl });
            }
            catch (OAuthException ex)
            {
                return OAuthError(ex);
            }
        }

        [HttpPost("token")]
        [AllowAnonymous]
        [EnableCors("McpPublicCors")]
        public async Task<IActionResult> Token(CancellationToken cancellationToken)
        {
            Response.Headers["Cache-Control"] = "no-store";
            Response.Headers["Pragma"] = "no-cache";

            try
            {
                string grantType = null;
                string code = null;
                string redirectUri = null;
                string clientId = null;
                string codeVerifier = null;
                string refreshToken = null;
                string scope = null;
                string resource = null;

                if (Request.HasFormContentType)
                {
                    var form = await Request.ReadFormAsync(cancellationToken);
                    grantType = form["grant_type"].FirstOrDefault();
                    code = form["code"].FirstOrDefault();
                    redirectUri = form["redirect_uri"].FirstOrDefault();
                    clientId = form["client_id"].FirstOrDefault();
                    codeVerifier = form["code_verifier"].FirstOrDefault();
                    refreshToken = form["refresh_token"].FirstOrDefault();
                    scope = form["scope"].FirstOrDefault();
                    resource = form["resource"].FirstOrDefault();
                }

                if (string.IsNullOrWhiteSpace(clientId))
                {
                    clientId = TryExtractBasicAuthClientId(Request.Headers["Authorization"].FirstOrDefault());
                }

                var origin = GetRequestOrigin();
                OAuthTokenResponse response = grantType switch
                {
                    "authorization_code" => await _oauthService.ExchangeAuthorizationCodeAsync(
                        code, redirectUri, clientId, codeVerifier, resource, origin, cancellationToken),
                    "refresh_token" => await _oauthService.RefreshAccessTokenAsync(
                        refreshToken, clientId, scope, resource, origin, cancellationToken),
                    _ => throw new OAuthException("unsupported_grant_type", $"Grant type '{grantType ?? string.Empty}' is not supported.")
                };

                return Ok(response);
            }
            catch (OAuthException ex)
            {
                return OAuthError(ex);
            }
        }

        [HttpPost("revoke")]
        [AllowAnonymous]
        [EnableCors("McpPublicCors")]
        public async Task<IActionResult> Revoke(CancellationToken cancellationToken)
        {
            string token = null;
            if (Request.HasFormContentType)
            {
                var form = await Request.ReadFormAsync(cancellationToken);
                token = form["token"].FirstOrDefault();
            }

            await _oauthService.RevokeTokenAsync(token, cancellationToken);
            return Ok();
        }

        private IActionResult OAuthError(OAuthException ex)
        {
            return StatusCode(ex.StatusCode, new
            {
                error = ex.Error,
                error_description = ex.ErrorDescription
            });
        }

        private string GetRequestOrigin()
        {
            return $"{Request.Scheme}://{Request.Host}";
        }

        private static string TryExtractBasicAuthClientId(string authHeader)
        {
            if (string.IsNullOrWhiteSpace(authHeader) ||
                !authHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                var raw = Encoding.UTF8.GetString(Convert.FromBase64String(authHeader.Substring(6).Trim()));
                var sep = raw.IndexOf(':');
                var rawClientId = sep >= 0 ? raw.Substring(0, sep) : raw;
                return Uri.UnescapeDataString(rawClientId);
            }
            catch
            {
                return null;
            }
        }
    }
}
