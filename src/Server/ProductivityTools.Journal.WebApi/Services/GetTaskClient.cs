using Microsoft.AspNetCore.Http;
using ProductivityTools.Meetings.CoreObjects;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ProductivityTools.Journal.WebApi.Services
{
    public class GetTaskAddToInboxRequest
    {
        public int InboxElementId { get; set; }
        public string Name { get; set; }
        public string Details { get; set; }
        public string DetailsType { get; set; }
        public string ExternalId { get; set; }
        public string SourceUrl { get; set; }
    }

    public class GetTaskAddToInboxResponse
    {
        public int ElementId { get; set; }
        public int ParentId { get; set; }
        public string InboxName { get; set; }
        public int Status { get; set; }
        public bool AlreadyExisted { get; set; }
    }

    public class GetTaskClientException : Exception
    {
        public int StatusCode { get; }
        public string ErrorCode { get; }
        public string ErrorMessage { get; }
        public string RawBody { get; }

        public GetTaskClientException(
            int statusCode,
            string errorCode,
            string errorMessage,
            string rawBody = null,
            Exception innerException = null)
            : base(errorMessage ?? errorCode ?? $"GetTask3 request failed with HTTP {statusCode}.", innerException)
        {
            StatusCode = statusCode;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
            RawBody = rawBody;
        }
    }

    public interface IGetTaskClient
    {
        Task<List<GetTaskInboxDto>> GetInboxesAsync(string authorizationHeader, CancellationToken cancellationToken = default);
        Task<GetTaskAddToInboxResponse> AddToInboxAsync(GetTaskAddToInboxRequest request, string authorizationHeader, CancellationToken cancellationToken = default);
    }

    public class GetTaskClient : IGetTaskClient
    {
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        private readonly HttpClient _httpClient;

        public GetTaskClient(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<List<GetTaskInboxDto>> GetInboxesAsync(string authorizationHeader, CancellationToken cancellationToken = default)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, "Task/Inboxes");
            AttachAuthorizationHeader(message, authorizationHeader);

            using var response = await SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            EnsureSuccessOrThrow(response.StatusCode, body);

            if (string.IsNullOrWhiteSpace(body))
            {
                return new List<GetTaskInboxDto>();
            }

            var result = JsonSerializer.Deserialize<List<GetTaskInboxDto>>(body, SerializerOptions);
            return result ?? new List<GetTaskInboxDto>();
        }

        public async Task<GetTaskAddToInboxResponse> AddToInboxAsync(GetTaskAddToInboxRequest request, string authorizationHeader, CancellationToken cancellationToken = default)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "Task/AddToInbox")
            {
                Content = new StringContent(JsonSerializer.Serialize(request, SerializerOptions), Encoding.UTF8, "application/json")
            };
            AttachAuthorizationHeader(message, authorizationHeader);

            using var response = await SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            EnsureSuccessOrThrow(response.StatusCode, body);

            var result = JsonSerializer.Deserialize<GetTaskAddToInboxResponse>(body, SerializerOptions);
            if (result == null)
            {
                throw new GetTaskClientException(
                    StatusCodes.Status502BadGateway,
                    "GETTASK_INVALID_RESPONSE",
                    "GetTask3 returned an empty response.",
                    body);
            }

            return result;
        }

        private static void AttachAuthorizationHeader(HttpRequestMessage message, string authorizationHeader)
        {
            if (!string.IsNullOrWhiteSpace(authorizationHeader))
            {
                message.Headers.TryAddWithoutValidation("Authorization", authorizationHeader);
            }
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
        {
            try
            {
                return await _httpClient.SendAsync(message, cancellationToken);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new GetTaskClientException(
                    StatusCodes.Status503ServiceUnavailable,
                    "GETTASK_TIMEOUT",
                    "GetTask3 service timed out.",
                    null,
                    ex);
            }
            catch (HttpRequestException ex)
            {
                throw new GetTaskClientException(
                    StatusCodes.Status503ServiceUnavailable,
                    "GETTASK_UNAVAILABLE",
                    "GetTask3 service is unavailable.",
                    null,
                    ex);
            }
        }

        private static void EnsureSuccessOrThrow(HttpStatusCode statusCode, string body)
        {
            var codeInt = (int)statusCode;
            if (codeInt >= 200 && codeInt <= 299)
            {
                return;
            }

            TryParseErrorBody(body, out var parsedCode, out var parsedMessage);

            switch (statusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new GetTaskClientException(
                        StatusCodes.Status401Unauthorized,
                        parsedCode ?? "UNAUTHORIZED",
                        parsedMessage ?? "Unauthorized.",
                        body);
                case HttpStatusCode.Forbidden:
                    throw new GetTaskClientException(
                        StatusCodes.Status403Forbidden,
                        parsedCode ?? "FORBIDDEN",
                        parsedMessage ?? "Forbidden.",
                        body);
                case HttpStatusCode.BadRequest:
                    throw new GetTaskClientException(
                        StatusCodes.Status400BadRequest,
                        parsedCode ?? "BAD_REQUEST",
                        parsedMessage ?? "Invalid GetTask3 request.",
                        body);
                case HttpStatusCode.NotFound:
                    throw new GetTaskClientException(
                        StatusCodes.Status404NotFound,
                        parsedCode ?? "NOT_FOUND",
                        parsedMessage ?? "Requested GetTask3 resource was not found.",
                        body);
                case HttpStatusCode.Conflict:
                    throw new GetTaskClientException(
                        StatusCodes.Status409Conflict,
                        parsedCode ?? "CONFLICT",
                        parsedMessage ?? "Conflict while creating GetTask3 task.",
                        body);
                default:
                    throw new GetTaskClientException(
                        StatusCodes.Status502BadGateway,
                        parsedCode ?? "GETTASK_BAD_GATEWAY",
                        parsedMessage ?? $"GetTask3 returned HTTP {codeInt}.",
                        body);
            }
        }

        private static void TryParseErrorBody(string body, out string code, out string message)
        {
            code = null;
            message = null;
            if (string.IsNullOrWhiteSpace(body))
            {
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "code", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        code = prop.Value.GetString();
                    }
                    else if (string.Equals(prop.Name, "message", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        message = prop.Value.GetString();
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore non-JSON upstream error payloads
            }
        }
    }
}
